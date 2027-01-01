// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Engine;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// The startup timeline: one plain run-output line per moment, <c>startup event=&lt;name&gt; ms=&lt;elapsed&gt;</c>, counted
/// from main, each written once, and nothing after ready but the boot show's end.
/// </summary>
public sealed class StartupTimelineTests
{
    private const long OnlineAt = 372_366_687_637_584;

    // Host nanoseconds hold a timestamp of the run's clock: one from a FakeTimeProvider's default start (ticks since year 1)
    // would not fit, so the clock starts where a machine's uptime clock might.
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(1, 1, 2, 0, 0, 0, TimeSpan.Zero));
    private readonly List<string> _lines = [];
    private readonly StartupOnlineSwitch _online = new();
    private readonly long _zero;

    public StartupTimelineTests() => _zero = _clock.GetTimestamp();

    [Fact]
    public void CreatingItWritesMainAtZero()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(_clock).Use(FakeStartupOnline.Create(_online));
        _clock.Advance(TimeSpan.FromMilliseconds(30));

        _ = Create();

        _lines.Should().Equal("startup event=main ms=0");
    }

    [Fact]
    public void EachMomentIsWrittenOnceWithTheWholeMillisecondsSinceMain()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(_clock).Use(FakeStartupOnline.Create(_online));
        IStartupTimeline startup = Create();

        _clock.Advance(TimeSpan.FromMilliseconds(412.7));
        startup.FirstFrame();
        _clock.Advance(TimeSpan.FromMilliseconds(100));
        startup.FirstFrame();
        startup.FellBack();
        _clock.Advance(TimeSpan.FromMilliseconds(250));
        startup.FellBack();
        _clock.Advance(TimeSpan.FromMilliseconds(1000));
        Online();

        _lines.Should().Equal(
            "startup event=main ms=0",
            "startup event=first-frame ms=412",
            "startup event=fallback ms=512",
            "startup event=ready ms=1762",
            "startup event=thump ms=1762");
    }

    [Fact]
    public void NoStartMomentIsWrittenAfterReady_AndTheTransitionIsRecordedOnce()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(_clock).Use(FakeStartupOnline.Create(_online));
        IStartupTimeline startup = Create();
        _online.GoOnline();

        startup.FirstFrame();
        startup.FellBack();
        startup.Failed();
        _online.GoOnline();

        _lines.Should().Equal("startup event=main ms=0", "startup event=ready ms=0", "startup event=thump ms=0");
    }

    [Fact]
    public void AFailureEndsTheStart()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(_clock).Use(FakeStartupOnline.Create(_online));
        IStartupTimeline startup = Create();
        _clock.Advance(TimeSpan.FromSeconds(15));
        startup.Failed();

        Online();

        _lines.Should().Equal("startup event=main ms=0", "startup event=failed ms=15000");
    }

    [Fact]
    public void TheBootShowsEndIsWrittenOnceAfterReady()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(_clock).Use(FakeStartupOnline.Create(_online));
        IStartupTimeline startup = Create();
        _clock.Advance(TimeSpan.FromMilliseconds(1200));
        Online();
        _clock.Advance(TimeSpan.FromMilliseconds(3300));

        startup.ShowFinished();
        startup.ShowFinished();
        startup.Failed();

        _lines.Should().Equal("startup event=main ms=0", "startup event=ready ms=1200", "startup event=thump ms=1200", "startup event=show-finished ms=4500");
    }

    [Fact]
    public void ReadyAndTheThumpAreWrittenOnlyForTheCommittedTransition_AndItsListenerHearsTheThumpOnce_ThenTheShowsEnd()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(_clock).Use(FakeStartupOnline.Create(_online));
        int heard = 0;
        IStartupTimeline startup = ServiceLookup.Get<StartupTimelineMaker>()(_zero, _lines.Add, () => heard++);
        _clock.Advance(TimeSpan.FromMilliseconds(1200));
        _lines.Should().Equal(["startup event=main ms=0"], "nothing but the committed transition writes ready or the thump");

        _online.GoOnline();
        _online.GoOnline(OnlineAt);
        heard.Should().Be(1, "the diagnostics run starts from the thump, once");
        _clock.Advance(TimeSpan.FromMilliseconds(2700));
        startup.ShowFinished();

        heard.Should().Be(1, "the show's end starts nothing more");
        _lines.Should().Equal("startup event=main ms=0", "startup event=ready ms=1200", "startup event=thump ms=1200", "startup event=show-finished ms=3900");
    }

    [Fact]
    public void AFailedStartHasNoShowEnd()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(_clock).Use(FakeStartupOnline.Create(_online));
        IStartupTimeline startup = Create();
        startup.Failed();

        Online();
        startup.ShowFinished();

        _lines.Should().Equal("startup event=main ms=0", "startup event=failed ms=0");
    }

    [Fact]
    public void ItNeedsAWriter()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(_clock).Use(FakeStartupOnline.Create(_online));
        Action noWriter = () => ServiceLookup.Get<StartupTimelineMaker>()(_zero, null!, static () => { });

        noWriter.Should().Throw<ArgumentNullException>().WithParameterName("write");
    }

    [Fact]
    public void TheTimelineOffersNoWayToWriteReadyOrTheThumpItself_NorToFollowAnotherSource()
    {
        string[] published = [.. typeof(StartupTimeline).GetMethods().Where(method => method.IsPublic).Select(method => method.Name)];

        published.Should().NotContain(["Ready", "Thump", "Follow", "Online"]);
        typeof(StartupTimeline).GetMethods().Where(method => method.IsPublic)
            .Should().NotContain(method => method.GetParameters().Any(parameter => parameter.ParameterType == typeof(IStartupOnline)));
    }

    [Fact]
    public void EveryCallerFacingMomentTogether_NeverWritesReadyOrTheThump_NorStartsTheDiagnosticsRun()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(_clock).Use(FakeStartupOnline.Create(_online));
        int heard = 0;
        IStartupTimeline startup = ServiceLookup.Get<StartupTimelineMaker>()(_zero, _lines.Add, () => heard++);

        startup.FirstFrame();
        startup.FellBack();
        startup.ShowFinished();
        new StartupOnlineSwitch().GoOnline(OnlineAt);

        heard.Should().Be(0);
        startup.OnlineAtNanoseconds.Should().BeNull();
        _lines.Should().NotContain(line => line.StartsWith("startup event=ready", StringComparison.Ordinal) || line.StartsWith("startup event=thump", StringComparison.Ordinal));
    }

    [Fact]
    public void ReadyAndTheThump_AreWrittenAtTheCommittedMoment_HoweverLateTheTransitionIsPublished()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(_clock).Use(FakeStartupOnline.Create(_online));
        _ = Create();
        _clock.Advance(TimeSpan.FromMilliseconds(1200));
        long committed = NowNanoseconds();

        _clock.Advance(TimeSpan.FromMilliseconds(340));
        _online.GoOnline(committed);

        _lines.Should().Equal("startup event=main ms=0", "startup event=ready ms=1200", "startup event=thump ms=1200");
    }

    [Fact]
    public void TheCommittedBoundarysMomentIsKept_AsTheBoundSourcePublishedIt()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(_clock).Use(FakeStartupOnline.Create(_online));
        IStartupTimeline startup = Create();

        _online.GoOnline(OnlineAt);

        startup.OnlineAtNanoseconds.Should().Be(OnlineAt);
    }

    private void Online() => _online.GoOnline();

    private long NowNanoseconds() => checked((long)((Int128)_clock.GetTimestamp() * 1_000_000_000 / _clock.TimestampFrequency));

    private IStartupTimeline Create() => ServiceLookup.Get<StartupTimelineMaker>()(_zero, _lines.Add, static () => { });
}
