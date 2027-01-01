// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Desktop.Browser;
using Denice.Engine;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>How every desktop keeps its one browser on the application session's current page.</summary>
public sealed class ApplicationPageFollowerTests
{
    private static readonly Uri Application = new("http://127.0.0.1:5000/");
    private readonly FakeTimeProvider clock = new();
    private readonly RecoveryScript script = new();
    private readonly List<string> startupLines = [];
    private readonly StatusLog status = new();
    private readonly long zero;
    private readonly IApplicationSession session;
    private ApplicationPageFollower follower = null!;
    private IStartupTimeline startup = null!;

    public ApplicationPageFollowerTests()
    {
        zero = clock.GetTimestamp();
        session = script.Session();
    }

    [Fact]
    public void TheSessionStartsOnlyAfterTheStartupPageHasLoadedAFrame()
    {
        using TestLayer layer = Begin();
        follower.Tick(hasFrame: false, session, startup);
        script.Ready = true;
        follower.Tick(hasFrame: false, session, startup);
        script.Starts.Should().Be(0);
        follower.Tick(hasFrame: true, session, startup);
        follower.Tick(hasFrame: true, session, startup);
        script.Starts.Should().Be(1);
        follower.SessionStarted.Should().BeTrue();
    }

    [Fact]
    public void AStartupPageThatNeverLoadsStopsStartupAfterFifteenSeconds()
    {
        using TestLayer layer = Begin();
        follower.Tick(hasFrame: false, session, startup);
        clock.Advance(TimeSpan.FromSeconds(15));
        Action tick = () => follower.Tick(hasFrame: false, session, startup);
        tick.Should().Throw<IOException>().WithMessage("*startup page*fifteen seconds*");
    }

    [Fact]
    public void AFailingStartupPageIsRetriedEverySecondThenGivenUp()
    {
        using TestLayer layer = Begin();
        StartSession();
        script.LoadError = "boom";
        follower.Tick(hasFrame: true, session, startup);
        script.Navigations.Should().BeEmpty();
        clock.Advance(TimeSpan.FromSeconds(1));
        follower.Tick(hasFrame: true, session, startup);
        script.Navigations.Should().ContainSingle().Which.AbsoluteUri.Should().StartWith(RecoveryScript.StartupAddress.AbsoluteUri);
        script.LoadError = "boom";
        clock.Advance(TimeSpan.FromSeconds(15));
        Action tick = () => follower.Tick(hasFrame: true, session, startup);
        tick.Should().Throw<IOException>().WithMessage("*bundled startup page could not load*boom*");
    }

    [Fact]
    public void AReadyRevisionOpensTheApplicationPageAndRecordsWhenItWasFirstReady()
    {
        using TestLayer layer = Begin();
        StartSession();
        script.State = new ApplicationPageState(2, Application, null);
        Poll();
        script.Last.Should().Be(ApplicationPageRevision.Of(Application, 2));
        follower.FirstApplicationReady.Should().BeNull();
        script.Ready = true;
        long readyAt = clock.GetTimestamp();
        follower.Tick(hasFrame: true, session, startup);
        follower.FirstApplicationReady.Should().Be(readyAt);
        follower.ShowingApplication.Should().BeTrue();
        startupLines.Should().Equal(["startup event=main ms=0"], "a loaded page is progress only: the start ends at the one transition to Online, never at the page's load");
    }

    [Fact]
    public void AnUnavailableServerShowsTheStartupPageWithItsReasonAsText()
    {
        using TestLayer layer = Begin();
        OpenApplication();
        script.State = new ApplicationPageState(3, null, "The DENICE server stopped. Restarting it.");
        Poll();
        script.Last.AbsoluteUri.Should().Be(RecoveryScript.StartupAddress.AbsoluteUri + "#" + Uri.EscapeDataString("The DENICE server stopped. Restarting it."));
        follower.ShowingApplication.Should().BeFalse();
        int navigations = script.Navigations.Count;
        Poll();
        script.Navigations.Should().HaveCount(navigations, "the same status is not reloaded");
        startupLines.Should().Contain(line => line.StartsWith("startup event=fallback", StringComparison.Ordinal), "a loaded page did not end the start, so falling back after it is still part of the start");
    }

    [Fact]
    public void AServerThatFailsBeforeReadyIsAStartupFallback()
    {
        using TestLayer layer = Begin();
        StartSession();
        script.State = new ApplicationPageState(1, null, "The DENICE server could not start.");
        Poll();
        script.State = new ApplicationPageState(2, null, "The DENICE server could not start.");
        Poll();
        startupLines.Should().ContainSingle(line => line.StartsWith("startup event=fallback ms=", StringComparison.Ordinal));
    }

    [Fact]
    public void AFailedApplicationLoadReturnsToTheStartupPageAndRetriesWithBackOff()
    {
        using TestLayer layer = Begin();
        OpenApplication();
        var retries = new List<double>();
        for (int failure = 0; failure < 5; failure++)
        {
            script.Ready = false;
            script.LoadError = "The application page returned HTTP 404.";
            follower.Tick(hasFrame: true, session, startup);
            script.Last.Fragment.Should().Contain("404");
            long failedAt = clock.GetTimestamp();
            while (script.Last != ApplicationPageRevision.Of(Application, 2))
            {
                clock.Advance(TimeSpan.FromMilliseconds(100));
                follower.Tick(hasFrame: true, session, startup);
            }

            retries.Add(clock.GetElapsedTime(failedAt).TotalSeconds);
        }

        retries.Should().Equal([1, 2, 4, 5, 5], (actual, expected) => Math.Abs(actual - expected) <= 0.11);
    }

    [Fact]
    public void AnApplicationPageThatDoesNotLoadInFifteenSecondsIsTreatedAsFailed()
    {
        using TestLayer layer = Begin();
        StartSession();
        script.State = new ApplicationPageState(2, Application, null);
        Poll();
        clock.Advance(TimeSpan.FromSeconds(15));
        follower.Tick(hasFrame: true, session, startup);
        script.Last.Fragment.Should().Contain("fifteen");
        startupLines.Should().Contain("startup event=fallback ms=" + (long)clock.GetElapsedTime(zero).TotalMilliseconds);
    }

    [Fact]
    public void AFailedApplicationLoad_IsThePageDown_AndTheStartupPageNeverMakesItUp()
    {
        using TestLayer layer = Begin();
        OpenApplication();
        script.Ready = false;
        script.LoadError = "The application page returned HTTP 404.";
        follower.Tick(hasFrame: true, session, startup);
        script.Ready = true;
        follower.Tick(hasFrame: true, session, startup);

        status.Reports.Should().Equal("webengine.page down The application page returned HTTP 404.");
    }

    [Fact]
    public void AnApplicationPageThatDoesNotLoadInFifteenSeconds_IsThePageDown()
    {
        using TestLayer layer = Begin();
        StartSession();
        script.State = new ApplicationPageState(2, Application, null);
        Poll();
        clock.Advance(TimeSpan.FromSeconds(15));
        follower.Tick(hasFrame: true, session, startup);

        status.Reports.Should().Equal("webengine.page down The application page did not load within fifteen seconds.");
    }

    [Fact]
    public void ANavigationThePageStartsItselfHasNoLoadDeadline()
    {
        using TestLayer layer = Begin();
        OpenApplication();
        int navigations = script.Navigations.Count;
        script.Ready = false;
        clock.Advance(TimeSpan.FromSeconds(20));
        follower.Tick(hasFrame: true, session, startup);
        script.Navigations.Should().HaveCount(navigations);
        script.LoadError = "The application page returned HTTP 404.";
        follower.Tick(hasFrame: true, session, startup);
        script.Last.Fragment.Should().Contain("404");
    }

    [Fact]
    public void ARestartAtTheSameAddressReloadsTheApplicationPage()
    {
        using TestLayer layer = Begin();
        OpenApplication();
        int navigations = script.Navigations.Count;
        script.State = new ApplicationPageState(9, Application, null);
        Poll();
        script.Navigations.Should().HaveCount(navigations + 1);
        script.Last.Should().Be(ApplicationPageRevision.Of(Application, 9));
    }

    [Fact]
    public void TheSessionIsReadAtMostEveryHundredMilliseconds()
    {
        using TestLayer layer = Begin();
        OpenApplication();
        int navigations = script.Navigations.Count;
        script.State = new ApplicationPageState(10, null, "down");
        clock.Advance(TimeSpan.FromMilliseconds(50));
        follower.Tick(hasFrame: true, session, startup);
        script.Navigations.Should().HaveCount(navigations);
        clock.Advance(TimeSpan.FromMilliseconds(50));
        follower.Tick(hasFrame: true, session, startup);
        script.Navigations.Should().HaveCount(navigations + 1);
    }

    /// <summary>
    /// Begins the test's layer, with the test's clock and the scripted browser, and creates the follower and the startup
    /// timeline on it.
    /// </summary>
    private TestLayer Begin()
    {
        TestLayer layer = TestLookup.Begin(Unfaked.Fail).Use<TimeProvider>(clock).Use(script.Browser())
            .Use(RecordingStatus.Create(status))
            .Use(FakeStartupOnline.Create(new StartupOnlineSwitch()))
            .Shared(_ => new ApplicationPageWatch());
        startup = new StartupTimeline(zero, startupLines.Add, () => { });
        follower = new ApplicationPageFollower();
        return layer;
    }

    private void StartSession()
    {
        script.Ready = true;
        follower.Tick(hasFrame: true, session, startup);
        script.Ready = false;
    }

    private void OpenApplication()
    {
        StartSession();
        script.State = new ApplicationPageState(2, Application, null);
        Poll();
        script.Ready = true;
        follower.Tick(hasFrame: true, session, startup);
    }

    private void Poll()
    {
        clock.Advance(TimeSpan.FromMilliseconds(100));
        follower.Tick(hasFrame: true, session, startup);
    }
}
