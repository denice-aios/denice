// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The application page's readiness (<see cref="IBrowserDiagnostics.WhenPageReadyAsync"/>) and its <c>webengine.page</c>
/// status, from the same frames and page check as the graphics: a revision is ready only once its page is loaded, its own
/// screen connection is present, fresh frames have flowed for a second counted from that connection, the graphics are Up
/// and its page check answered; an answer of another check or revision is not the check's; a lost connection is Down (a
/// failed load is the page follower's to report); waits for one revision share one check; and a wait stopped first names
/// what is still missing.
/// </summary>
public sealed partial class CefPlatformBrowserTests
{
    private const long Revision = 3;
    private static readonly Uri ApplicationAddress = new("http://127.0.0.1:5000/");

    // The page checks asked so far.
    private int PointerChecks => _runtime.View.Scripts.Count(script => script.Contains(PageQuestions.Answer + PageQuestions.Listening, StringComparison.Ordinal));

    [Fact]
    public async Task AnApplicationPage_IsReady_OnlyOnceConnected_DrawingForASecondFromItsConnection_AndItsCheckAnswered()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        (CefPlatformBrowser browser, Task watched) = StartApplicationPage();
        Task<PageReadiness> ready = ServiceLookup.Get<IBrowserDiagnostics>().WhenPageReadyAsync(Revision, CancellationToken.None);
        LoadApplicationPage();
        Pump(browser, TimeSpan.FromSeconds(1.2), answer: true, paint: true);
        _status.Reports.Should().Equal("webengine.graphics up gpu process 41 drawing the page for 1 s");
        PointerChecks.Should().Be(0, "the page has no screen connection yet");

        Screen(Revision, "connected");
        Pump(browser, TimeSpan.FromSeconds(0.9), answer: true, paint: true);
        PointerChecks.Should().Be(0, "the second of fresh frames counts from the connection");
        Pump(browser, TimeSpan.FromSeconds(0.2), answer: true, paint: true);
        _runtime.View.Scripts[^1].Should().Be(PageQuestions.Pointer(1, Revision));
        ready.IsCompleted.Should().BeFalse();

        Answer(PageQuestions.Listening + "1 3");
        Pump(browser, OneFrame, answer: false, paint: false);
        Answer(PageQuestions.PointerAnswered + "1 3 5 5");
        Pump(browser, OneFrame, answer: false, paint: false);

        (await ready).Should().Be(new PageReadiness(Revision, _clock.GetTimestamp()));
        _status.Reports.Should().Equal(
            "webengine.graphics up gpu process 41 drawing the page for 1 s",
            "webengine.page up page revision 3 loaded, connected, drawing and answering");
        (await ServiceLookup.Get<IBrowserDiagnostics>().WhenPageReadyAsync(Revision, CancellationToken.None)).Should().Be(await ready, "a ready revision answers at once");
        await Close(browser, watched);
    }

    [Fact]
    public async Task AReadyPageWantedFresh_IsCheckedAgainWhereItStands_NeverDown()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        (CefPlatformBrowser browser, Task watched) = StartApplicationPage();
        ConnectedAndChecked(browser);
        Answer(PageQuestions.Listening + "1 3");
        Pump(browser, OneFrame, answer: false, paint: false);
        Answer(PageQuestions.PointerAnswered + "1 3 5 5");
        Pump(browser, OneFrame, answer: false, paint: false);
        ApplicationPageWatch page = ServiceLookup.Get<ApplicationPageWatch>();
        PageReadiness first = page.Current!;

        long wanted = _clock.GetTimestamp();
        page.WantFresh(wanted);
        page.FreshWanted.Should().BeTrue();
        Pump(browser, OneFrame, answer: true, paint: true);
        _runtime.View.Scripts[^1].Should().Be(PageQuestions.Pointer(2, Revision), "the ready page is checked again where it stands");
        page.Current.Should().Be(first, "it stays ready while it is checked");
        Answer(PageQuestions.Listening + "2 3");
        Pump(browser, OneFrame, answer: false, paint: false);
        Answer(PageQuestions.PointerAnswered + "2 3 5 5");
        Pump(browser, OneFrame, answer: false, paint: false);

        page.Current!.PageRevision.Should().Be(Revision);
        page.Current.ReadyAt.Should().BeGreaterThan(wanted, "its readiness carries the later check's moment");
        page.FreshWanted.Should().BeFalse();
        _status.Reports.Should().NotContain(report => report.StartsWith("webengine.page down", StringComparison.Ordinal));
        await Close(browser, watched);
    }

    [Fact]
    public async Task AnAnswerOfAnotherCheckOrRevision_IsNotTheChecks()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        (CefPlatformBrowser browser, Task watched) = StartApplicationPage();
        Task<PageReadiness> ready = ServiceLookup.Get<IBrowserDiagnostics>().WhenPageReadyAsync(Revision, CancellationToken.None);
        ConnectedAndChecked(browser);
        int moves = _runtime.Events.Count(entry => entry.StartsWith("move ", StringComparison.Ordinal));

        Answer(PageQuestions.Listening + "1 2");
        Answer(PageQuestions.Listening + "2 3");
        Pump(browser, OneFrame, answer: false, paint: false);
        _runtime.Events.Count(entry => entry.StartsWith("move ", StringComparison.Ordinal)).Should().Be(moves, "neither answer is this check's");

        Answer(PageQuestions.Listening + "1 3");
        Pump(browser, OneFrame, answer: false, paint: false);
        Answer(PageQuestions.PointerAnswered + "1 2 5 5");
        Pump(browser, OneFrame, answer: false, paint: false);
        ready.IsCompleted.Should().BeFalse("a pointer answer of another revision is not this check's");

        Answer(PageQuestions.PointerAnswered + "1 3 5 5");
        Pump(browser, OneFrame, answer: false, paint: false);
        (await ready).PageRevision.Should().Be(Revision);
        await Close(browser, watched);
    }

    [Fact]
    public async Task AConnectionLostAfterItWasMade_IsThePageDown_CancelsItsCheck_AndANewConnectionIsCheckedAfresh()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        (CefPlatformBrowser browser, Task watched) = StartApplicationPage();
        Task<PageReadiness> ready = ServiceLookup.Get<IBrowserDiagnostics>().WhenPageReadyAsync(Revision, CancellationToken.None);
        ConnectedAndChecked(browser);

        Screen(Revision, "closed");
        Pump(browser, OneFrame, answer: true, paint: true);
        _status.Reports[^1].Should().Be("webengine.page down the screen connection of page revision 3 closed");
        PageCheckLines().Should().Equal("page check state=asked", "page check state=cancelled");

        Screen(Revision, "connected");
        Pump(browser, TimeSpan.FromSeconds(1.1), answer: true, paint: true);
        _runtime.View.Scripts[^1].Should().Be(PageQuestions.Pointer(2, Revision));
        Answer(PageQuestions.Listening + "2 3");
        Pump(browser, OneFrame, answer: false, paint: false);
        Answer(PageQuestions.PointerAnswered + "2 3 5 5");
        Pump(browser, OneFrame, answer: false, paint: false);
        (await ready).PageRevision.Should().Be(Revision);
        _status.Reports[^1].Should().StartWith("webengine.page up");
        await Close(browser, watched);
    }

    [Fact]
    public async Task WaitsForOneRevision_ShareOneCheck()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        (CefPlatformBrowser browser, Task watched) = StartApplicationPage();
        Task<PageReadiness> first = ServiceLookup.Get<IBrowserDiagnostics>().WhenPageReadyAsync(Revision, CancellationToken.None);
        Task<PageReadiness> second = ServiceLookup.Get<IBrowserDiagnostics>().WhenPageReadyAsync(Revision, CancellationToken.None);
        ConnectedAndChecked(browser);
        Pump(browser, TimeSpan.FromSeconds(1), answer: true, paint: true);
        Answer(PageQuestions.Listening + "1 3");
        Pump(browser, OneFrame, answer: false, paint: false);
        Answer(PageQuestions.PointerAnswered + "1 3 5 5");
        Pump(browser, OneFrame, answer: false, paint: false);

        (await first).Should().Be(await second);
        PointerChecks.Should().Be(1);
        await Close(browser, watched);
    }

    [Fact]
    public async Task AWaitStoppedFirst_NamesTheConditionStillMissing()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        (CefPlatformBrowser browser, Task watched) = StartApplicationPage();
        using var stop = new CancellationTokenSource();
        Task<PageReadiness> ready = ServiceLookup.Get<IBrowserDiagnostics>().WhenPageReadyAsync(Revision, stop.Token);
        LoadApplicationPage();
        Pump(browser, TimeSpan.FromSeconds(1.2), answer: true, paint: true);

        await stop.CancelAsync();

        OperationCanceledException stopped = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ready);
        stopped.Message.Should().Be("the screen connection of page revision 3");
        await Close(browser, watched);
    }

    [Fact]
    public async Task ALossOfTheGraphics_EndsThePagesReadiness()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        (CefPlatformBrowser browser, Task first) = StartApplicationPage();
        Task<PageReadiness> ready = ServiceLookup.Get<IBrowserDiagnostics>().WhenPageReadyAsync(Revision, CancellationToken.None);
        ConnectedAndChecked(browser);
        Answer(PageQuestions.Listening + "1 3");
        Pump(browser, OneFrame, answer: false, paint: false);
        Answer(PageQuestions.PointerAnswered + "1 3 5 5");
        Pump(browser, OneFrame, answer: false, paint: false);
        _ = await ready;

        _exits.Exit(41, 11);
        await first;
        Pump(browser, OneFrame, answer: false, paint: false);

        ServiceLookup.Get<IBrowserDiagnostics>().WhenPageReadyAsync(Revision, CancellationToken.None).IsCompleted.Should().BeFalse("the page the lost graphics drew is ready no more");
        await Close(browser, Task.CompletedTask);
    }

    [Fact]
    public async Task APageThatIsNotAnApplicationPage_IsNeverChecked_NorReported()
    {
        using TestLayer layer = Begin();
        using BrowserMixer mixer = StartMixer();
        (CefPlatformBrowser browser, Task watched) = StartWithProcess41();
        Load();
        Screen(Revision, "connected");
        Pump(browser, TimeSpan.FromSeconds(2.5), answer: true, paint: true);

        PointerChecks.Should().Be(0);
        _status.Reports.Should().Equal("webengine.graphics up gpu process 41 drawing the page for 1 s");
        await Close(browser, watched);
    }

    private static Uri ApplicationPage() => ApplicationPageRevision.Of(ApplicationAddress, Revision);

    // Starts the browser on the application page of the revision, with its graphics in their own process, process 41
    // announced.
    private static Started StartApplicationPage()
    {
        var browser = new CefPlatformBrowser();
        browser.Start(ApplicationPage(), 10, 10);
        return new Started(browser, ServiceLookup.Get<GraphicsProcessReporter>().Announced(41));
    }

    // The application page loads.
    private void LoadApplicationPage()
    {
        _runtime.State!.OnLoadStart(true);
        _runtime.State.OnLoadEnd(true, ApplicationPage().AbsoluteUri, 200);
    }

    // The page reports its screen connection: "connected" or "closed".
    private void Screen(long revision, string state) =>
        Assert.True(_runtime.State!.OnConsoleMessage(string.Create(CultureInfo.InvariantCulture, $"denice:screen {revision} {state}")));

    // The application page loads, draws, connects, draws a second from its connection, and its first check is asked.
    private void ConnectedAndChecked(CefPlatformBrowser browser)
    {
        LoadApplicationPage();
        Pump(browser, TimeSpan.FromSeconds(1.2), answer: true, paint: true);
        Screen(Revision, "connected");
        Pump(browser, TimeSpan.FromSeconds(1.1), answer: true, paint: true);
        _runtime.View.Scripts[^1].Should().Be(PageQuestions.Pointer(1, Revision));
    }
}
