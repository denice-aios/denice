// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Engine;
using Denice.Scripting.Values;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// The one status door (status engineering design S1, S2, S3): states Up and Down only, the closed list of dotted part
/// names, one run-output line for each change and none for a repeat, the line's milliseconds from the door's start (the run's zero once the startup timeline gives it), and the
/// script's fact read through it.
/// </summary>
public sealed class PartStatusTests : IDisposable
{
    private readonly FakeTimeProvider _time = new();
    private readonly RecordingConsole _console = new();
    private readonly TestLayer _registered = TestLookup.Begin(Unfaked.Fail).Register(Engine.Registration.Register).Register(Scripting.Registration.Register);

    /// <inheritdoc />
    public void Dispose() => _registered.Dispose();

    [Fact]
    public void EachChange_WritesOneLine_FromTheRunsZero_AndARepeatWritesNone()
    {
        using TestLayer t = Layer();
        IStatus status = ServiceLookup.Get<IStatus>();

        _time.Advance(TimeSpan.FromMilliseconds(1200));
        status.Report(IStatus.WebEngineGraphics, PartState.Up, "gpu process 41 started");
        status.Report(IStatus.WebEngineGraphics, PartState.Up, "again");
        _time.Advance(TimeSpan.FromMilliseconds(300));
        status.Report(IStatus.WebEngineGraphics, PartState.Down, "gpu process 41 exited 139");

        _console.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Should().Equal(
            "status part=webengine.graphics state=up reason=\"gpu process 41 started\" ms=1200",
            "status part=webengine.graphics state=down reason=\"gpu process 41 exited 139\" ms=1500");
    }

    [Fact]
    public void ARunsStatusLines_CountFromTheZeroItsStartupLinesCountFrom()
    {
        using TestLayer t = Layer();
        _time.Advance(TimeSpan.FromMilliseconds(5000));
        long zero = _time.GetTimestamp();
        _ = ServiceLookup.Get<StartupTimelineMaker>()(zero, static _ => { }, static () => { });

        _time.Advance(TimeSpan.FromMilliseconds(250));
        ServiceLookup.Get<IStatus>().Report(IStatus.WebEngineGraphics, PartState.Up, "gpu process 41 started");

        _console.Output.Should().EndWith(" ms=250\n");
    }

    [Fact]
    public void APart_IsUnknownUntilItReports_ThenReadsItsLatestState()
    {
        using TestLayer t = Layer();
        IStatus status = ServiceLookup.Get<IStatus>();

        status.Read(IStatus.WebEngineGraphics).Should().Be(new MachineFact<PartState>(MachineFactState.Unknown, "webengine.graphics has not reported yet."));
        status.AnyDown.Should().BeFalse();

        status.Report(IStatus.WebEngineGraphics, PartState.Down, "ended");
        status.Read(IStatus.WebEngineGraphics).Should().Be(new MachineFact<PartState>(PartState.Down));
        status.AnyDown.Should().BeTrue();

        status.Report(IStatus.WebEngineGraphics, PartState.Up, "started");
        status.Read(IStatus.WebEngineGraphics).Should().Be(new MachineFact<PartState>(PartState.Up));
        status.AnyDown.Should().BeFalse();
    }

    [Fact]
    public void ANameNotOnTheList_OrAnEmptyReason_IsRefused()
    {
        using TestLayer t = Layer();
        IStatus status = ServiceLookup.Get<IStatus>();

        status.Invoking(s => s.Report("webengine.renderer", PartState.Down, "ended")).Should().Throw<ArgumentException>()
            .WithMessage("webengine.renderer is not a part; the parts are webengine.graphics, webserver.application, webengine.page, webengine.audio, denice.audio.*");
        status.Invoking(s => s.Read("webengine")).Should().Throw<ArgumentException>();
        status.Invoking(s => s.Report(IStatus.WebEngineGraphics, PartState.Up, string.Empty)).Should().Throw<ArgumentException>();
        _console.Output.Should().BeEmpty();
    }

    [Fact]
    public void TheScriptsFact_IsThePartsStateAsItsWord_OrUnknownWithTheReason()
    {
        using TestLayer t = Layer();
        IStatus status = ServiceLookup.Get<IStatus>();
        IScriptFacts facts = ServiceLookup.Get<IScriptFacts>();

        facts.Knows(IStatus.WebEngineGraphics).Should().BeTrue();
        facts.Knows("webengine.renderer").Should().BeFalse();
        facts.Read(IStatus.WebEngineGraphics).Reason.Should().Be("webengine.graphics has not reported yet.");
        facts.Read(IStatus.WebEngineGraphics).Value.Should().BeNull();
        status.Report(IStatus.WebEngineGraphics, PartState.Up, "started");
        ScriptValue.Same(facts.Read(IStatus.WebEngineGraphics).Value!, ScriptValue.Text("up")).Should().BeTrue();
        status.Report(IStatus.WebEngineGraphics, PartState.Down, "ended");
        ScriptValue.Same(facts.Read(IStatus.WebEngineGraphics).Value!, ScriptValue.Text("down")).Should().BeTrue();
    }

    [Fact]
    public void TheScriptsFacts_ReadEachAudioPart_AndTheSystemStaysDegradedUntilTheLastDownPartRecovers()
    {
        using TestLayer t = Layer();
        IStatus status = ServiceLookup.Get<IStatus>();
        IScriptFacts facts = ServiceLookup.Get<IScriptFacts>();

        facts.Knows(IStatus.WebEngineAudio).Should().BeTrue();
        facts.Knows(IStatus.DeniceAudio).Should().BeTrue();
        facts.Read(IStatus.DeniceAudio).Reason.Should().Be("denice.audio has not reported yet.");
        status.Report(IStatus.WebEngineAudio, PartState.Down, "the start went online without it");
        status.Report(IStatus.DeniceAudio, PartState.Down, "the output device was lost");
        ScriptValue.Same(facts.Read(IStatus.WebEngineAudio).Value!, ScriptValue.Text("down")).Should().BeTrue();
        ScriptValue.Same(facts.Read(IStatus.DeniceAudio).Value!, ScriptValue.Text("down")).Should().BeTrue();
        ScriptValue.Same(facts.Read("system.degraded").Value!, ScriptValue.Truth(true)).Should().BeTrue();

        status.Report(IStatus.DeniceAudio, PartState.Up, "the output delivered again");
        ScriptValue.Same(facts.Read(IStatus.DeniceAudio).Value!, ScriptValue.Text("up")).Should().BeTrue();
        ScriptValue.Same(facts.Read(IStatus.WebEngineAudio).Value!, ScriptValue.Text("down")).Should().BeTrue("one part recovering clears only its own state");
        ScriptValue.Same(facts.Read("system.degraded").Value!, ScriptValue.Truth(true)).Should().BeTrue("Web Audio is still Down");

        status.Report(IStatus.WebEngineAudio, PartState.Up, "a page stream played");
        ScriptValue.Same(facts.Read("system.degraded").Value!, ScriptValue.Truth(false)).Should().BeTrue();
    }

    // The fake clock and console above the real status door and facts (each assembly's own registrations, beneath).
    private TestLayer Layer() => TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(_time).Use(_console.Console);
}
