// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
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
    private readonly FakeTimeProvider _clock = new();
    private readonly List<string> _lines = [];
    private readonly long _zero;

    public StartupTimelineTests() => _zero = _clock.GetTimestamp();

    [Fact]
    public void CreatingItWritesMainAtZero()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(_clock);
        _clock.Advance(TimeSpan.FromMilliseconds(30));

        _ = Create();

        _lines.Should().Equal("startup event=main ms=0");
    }

    [Fact]
    public void EachMomentIsWrittenOnceWithTheWholeMillisecondsSinceMain()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(_clock);
        IStartupTimeline startup = Create();

        _clock.Advance(TimeSpan.FromMilliseconds(412.7));
        startup.FirstFrame();
        _clock.Advance(TimeSpan.FromMilliseconds(100));
        startup.FirstFrame();
        startup.FellBack();
        _clock.Advance(TimeSpan.FromMilliseconds(250));
        startup.FellBack();
        _clock.Advance(TimeSpan.FromMilliseconds(1000));
        startup.Ready();

        _lines.Should().Equal(
            "startup event=main ms=0",
            "startup event=first-frame ms=412",
            "startup event=fallback ms=512",
            "startup event=ready ms=1762");
    }

    [Fact]
    public void NothingIsWrittenAfterReady()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(_clock);
        IStartupTimeline startup = Create();
        startup.Ready();

        startup.FirstFrame();
        startup.FellBack();
        startup.Failed();
        startup.Ready();

        _lines.Should().Equal("startup event=main ms=0", "startup event=ready ms=0");
    }

    [Fact]
    public void AFailureEndsTheStart()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(_clock);
        IStartupTimeline startup = Create();
        _clock.Advance(TimeSpan.FromSeconds(15));
        startup.Failed();

        startup.Ready();

        _lines.Should().Equal("startup event=main ms=0", "startup event=failed ms=15000");
    }

    [Fact]
    public void TheBootShowsEndIsWrittenOnceAfterReady()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(_clock);
        IStartupTimeline startup = Create();
        _clock.Advance(TimeSpan.FromMilliseconds(1200));
        startup.Ready();
        _clock.Advance(TimeSpan.FromMilliseconds(3300));

        startup.ShowFinished();
        startup.ShowFinished();
        startup.Failed();

        _lines.Should().Equal("startup event=main ms=0", "startup event=ready ms=1200", "startup event=show-finished ms=4500");
    }

    [Fact]
    public void TheThumpIsWrittenOnceAfterReady_AndItsListenerHearsItOnce_ThenTheShowsEnd()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(_clock);
        int heard = 0;
        IStartupTimeline startup = ServiceLookup.Get<StartupTimelineMaker>()(_zero, _lines.Add, () => heard++);
        _clock.Advance(TimeSpan.FromMilliseconds(1200));
        startup.Ready();
        _clock.Advance(TimeSpan.FromMilliseconds(1100));

        startup.Thump();
        startup.Thump();
        heard.Should().Be(1, "the diagnostics run starts from the thump, once");
        _clock.Advance(TimeSpan.FromMilliseconds(2700));
        startup.ShowFinished();

        heard.Should().Be(1, "the show's end starts nothing more");
        _lines.Should().Equal("startup event=main ms=0", "startup event=ready ms=1200", "startup event=thump ms=2300", "startup event=show-finished ms=5000");
    }

    [Fact]
    public void AFailedStartHasNoShowEnd()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(_clock);
        IStartupTimeline startup = Create();
        startup.Failed();

        startup.Thump();
        startup.ShowFinished();

        _lines.Should().Equal("startup event=main ms=0", "startup event=failed ms=0");
    }

    [Fact]
    public void ItNeedsAWriter()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(_clock);
        Action noWriter = () => ServiceLookup.Get<StartupTimelineMaker>()(_zero, null!, static () => { });

        noWriter.Should().Throw<ArgumentNullException>().WithParameterName("write");
    }

    private IStartupTimeline Create() => ServiceLookup.Get<StartupTimelineMaker>()(_zero, _lines.Add, static () => { });
}
