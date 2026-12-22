// Copyright (c) Denice.ai. All rights reserved.

using System.Threading.Channels;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Scripting;
using Denice.Scripting.Actions;
using Denice.Scripting.Run;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// Each component's crash and matching wait as a script runs them (Diagnostics run control, "Failure &amp; recovery" and the
/// shared wait contract), the same checks for <c>webengine.graphics</c> and <c>webserver.application</c>: a crash takes no
/// parameters and returns once accepted, the run keeping its watch, replacing and disposing an earlier one, and disposing
/// every watch it keeps when it finishes, passed, failed or stopped; a refused crash fails its step with the owner's reason
/// and keeps no watch; a wait needs an explicit timeout greater than zero, uses the watch of the crash before it (none
/// without one), passes with the component's evidence written on the run's clock, fails at its timeout naming the
/// component, the timeout and the condition still missing, and is stopped by stopping the run. The specification's
/// graphics-crash and web-server examples load through the engine, and the graphics one runs. The components are the
/// test's; the clock is fake, advanced timer by timer.
/// </summary>
public sealed class ComponentActionTests : IDisposable
{
    private const string GraphicsCrash = """
        language: denice-script/1
        run:
        - call:
            action: diagnostics.show
            with:
              card: message
              message: Display Graphics System Crash
        - call:
            action: diagnostics.show
            with:
              card: os
        - call:
            action: pause
            with:
              seconds: 1
        - call:
            action: webengine.graphics.crash
        - call:
            action: webengine.graphics.wait
            with:
              timeout: 30
        - call:
            action: pause
            with:
              seconds: 1
        - call:
            action: diagnostics.show
            with:
              card: cpu
        - call:
            action: pause
            with:
              seconds: 1
        - call:
            action: application.stop
        - end:
        """;

    private const string RecoveryWithTones = """
        language: denice-script/1
        run:
        - call:
            action: fixture.wait
            with:
              name: boot-audio-ended
              timeout: 45
        - call:
            action: diagnostics.mark
            with:
              name: recovery-measurement
        - call:
            action: diagnostics.audio.tone
            with:
              name: before
              frequencyHz: 440
              seconds: 1
              level: 0.25
              channel: both
              timeout: 5
        - call:
            action: webserver.application.crash
        - call:
            action: webserver.application.wait
            with:
              timeout: 30
        - call:
            action: diagnostics.audio.tone
            with:
              name: after
              frequencyHz: 440
              seconds: 1
              level: 0.25
              channel: both
              timeout: 5
        - call:
            action: diagnostics.wait
            with:
              since: recovery-measurement
              seconds: 6
        - call:
            action: application.stop
        - end:
        """;

    private const string RecoveryWithoutTones = """
        language: denice-script/1
        run:
        - call:
            action: fixture.wait
            with:
              name: boot-audio-ended
              timeout: 45
        - call:
            action: diagnostics.mark
            with:
              name: recovery-measurement
        - call:
            action: webserver.application.crash
        - call:
            action: webserver.application.wait
            with:
              timeout: 30
        - call:
            action: diagnostics.wait
            with:
              since: recovery-measurement
              seconds: 6
        - call:
            action: application.stop
        - end:
        """;

    private readonly ScriptRunLog _log = new();
    private readonly FakeTimeProvider _time = new();
    private readonly RecordingConsole _console = new();
    private readonly Channel<TimeSpan> _timers = Channel.CreateUnbounded<TimeSpan>();
    private readonly TimeProvider _clock;
    private readonly ComponentCalls _graphics;
    private readonly ComponentCalls _server;
    private readonly TestLayer _registered = TestLookup.Begin(Unfaked.Fail).Register(Engine.Registration.Register).Register(Scripting.Registration.Register);

    public ComponentActionTests()
    {
        _clock = ObservedClock.Create(_time, _timers.Writer);
        _graphics = new ComponentCalls(_clock);
        _server = new ComponentCalls(_clock);
    }

    public static TheoryData<string> Parts() => new() { IStatus.WebEngineGraphics, IStatus.WebServerApplication };

    public static TheoryData<string, string> Refusals() => new()
    {
        { "{ action: webengine.graphics.wait }", "Line 3: webengine.graphics.wait needs parameter timeout:." },
        { "{ action: webserver.application.wait }", "Line 3: webserver.application.wait needs parameter timeout:." },
        { "{ action: webengine.graphics.wait, with: { timeout: 0 } }", "Line 3: parameter timeout: is a number greater than 0, not 0." },
        { "{ action: webserver.application.wait, with: { timeout: -5 } }", "Line 3: parameter timeout: is a number greater than 0, not -5." },
        { "{ action: webengine.graphics.wait, with: { timeout: soon } }", "Line 3: parameter timeout: is a number greater than 0, not soon." },
        { "{ action: webserver.application.wait, with: { timeout: 30, after: crash } }", "Line 3: webserver.application.wait takes parameter timeout:, not after:." },
        { "{ action: webserver.application.crash, with: { timeout: 30 } }", "Line 3: webserver.application.crash takes no parameters, not timeout:." },
        { "{ action: webengine.graphics.crash, with: { timeout: 30 } }", "Line 3: webengine.graphics.crash takes no parameters, not timeout:." },
    };

    /// <inheritdoc />
    public void Dispose() => _registered.Dispose();

    [Theory]
    [MemberData(nameof(Refusals))]
    public void Load_RefusesAWaitWithoutAnExplicitTimeoutGreaterThanZero_AndACrashWithParameters(string call, string message)
    {
        using TestLayer t = Layer();
        Action load = () => ScriptEngine.Create().Load(TestScripts.Script($"- call: {call}", "- end:"));

        ScriptException refused = load.Should().Throw<ScriptException>().Which;

        refused.Gate.Should().Be(ScriptGate.Meaning);
        refused.Message.Should().Be(message);
    }

    [Theory]
    [MemberData(nameof(Parts))]
    public async Task ACrashThenItsWait_TheWaitUsesTheCrashsWatch_PassesWithTheEvidence_AndTheFinishDisposesTheWatch(string part)
    {
        using TestLayer t = Layer();
        _ = ServiceLookup.Get<IRunClock>().Milliseconds;
        long failedAt = _time.GetTimestamp() + _time.TimestampFrequency;
        long readyAt = failedAt + (3 * _time.TimestampFrequency);
        Component(part).Recovered = new RecoveryEvidence(part, failedAt, readyAt, 7);

        RunSnapshot end = await RunAsync(TestScripts.Script($"- call: {{ action: {part}.crash }}", $"- call: {{ action: {part}.wait, with: {{ timeout: 30 }} }}", "- end:"));

        end.State.Should().Be(StepState.Passed);
        TestRecoveryWatch watch = Component(part).Watches.Should().ContainSingle().Subject;
        Component(part).WaitedAfter.Should().Equal(watch);
        watch.Disposals.Should().Be(1, "the run's finish disposes the watch it keeps");
        Other(part).Watches.Should().BeEmpty("each component keeps its own watch");
        _console.Output.Split('\n').Should().Contain($"{part} recovered revision=7 failed=1000 ready=4000");
        end.Steps[0].Stage.Should().Be("The crash was forced");
    }

    [Theory]
    [MemberData(nameof(Parts))]
    public async Task AWaitWithoutACrash_IsGivenNoWatch_AndItsEvidenceHasNoFailure(string part)
    {
        using TestLayer t = Layer();
        _ = ServiceLookup.Get<IRunClock>().Milliseconds;
        Component(part).Recovered = new RecoveryEvidence(part, null, _time.GetTimestamp(), 3);

        RunSnapshot end = await RunAsync(TestScripts.Script($"- call: {{ action: {part}.wait, with: {{ timeout: 5 }} }}", "- end:"));

        end.State.Should().Be(StepState.Passed);
        Component(part).WaitedAfter.Should().ContainSingle().Which.Should().BeNull();
        _console.Output.Split('\n').Should().Contain($"{part} recovered revision=3 failed=none ready=0");
    }

    [Theory]
    [MemberData(nameof(Parts))]
    public async Task ARepeatedCrash_ReplacesAndDisposesTheEarlierWatch_AndTheWaitUsesTheLatest(string part)
    {
        using TestLayer t = Layer();
        Component(part).Recovered = new RecoveryEvidence(part, 1, 2, 9);

        RunSnapshot end = await RunAsync(TestScripts.Script(
            $"- call: {{ action: {part}.crash }}",
            $"- call: {{ action: {part}.crash }}",
            $"- call: {{ action: {part}.wait, with: {{ timeout: 30 }} }}",
            "- end:"));

        end.State.Should().Be(StepState.Passed);
        Component(part).Watches.Select(watch => watch.Number).Should().Equal(1, 2);
        Component(part).WaitedAfter.Should().Equal(Component(part).Watches[1]);
        Component(part).Watches.Select(watch => watch.Disposals).Should().Equal([1, 1], "the second crash disposed the first watch, the finish the second");
    }

    [Theory]
    [MemberData(nameof(Parts))]
    public async Task AWaitThatReachesItsTimeout_FailsNamingTheComponentTheTimeoutAndTheMissingCondition_AndTheWatchIsDisposed(string part)
    {
        using TestLayer t = Layer();
        Component(part).Missing = "the input-check reply of page revision 4";

        RunSnapshot end = await RunAsync(TestScripts.Script(
            $"- call: {{ action: {part}.crash }}",
            $"- call: {{ action: {part}.wait, with: {{ timeout: 2.5 }} }}",
            "- call: { action: application.stop }",
            "- end:"));

        end.State.Should().Be(StepState.Failed);
        end.Steps.Select(step => step.State).Should().Equal(StepState.Passed, StepState.Failed, StepState.Skipped, StepState.Skipped);
        end.Reason.Should().Be($"{part} did not recover within 2.5 seconds; still missing: the input-check reply of page revision 4");
        Component(part).Watches.Should().ContainSingle().Which.Disposals.Should().Be(1, "a failed run disposes its watches");
    }

    [Theory]
    [MemberData(nameof(Parts))]
    public async Task AWaitIsStoppedByStoppingTheRun_NotTimedOut_AndTheWatchIsDisposed(string part)
    {
        using var stopping = new CancellationTokenSource();
        using TestLayer t = Layer();

        RunSnapshot end = await RunAsync(
            TestScripts.Script($"- call: {{ action: {part}.crash }}", $"- call: {{ action: {part}.wait, with: {{ timeout: 30 }} }}", "- end:"),
            _ => stopping.Cancel(),
            stopping.Token);

        end.State.Should().Be(StepState.Stopped);
        end.Steps[1].State.Should().Be(StepState.Stopped);
        end.Reason.Should().Be("The run was stopped.");
        Component(part).Watches.Should().ContainSingle().Which.Disposals.Should().Be(1, "a stopped run disposes its watches");
    }

    [Theory]
    [MemberData(nameof(Parts))]
    public async Task ARefusedCrash_FailsItsStepWithTheOwnersReason_AndKeepsNoWatch(string part)
    {
        using TestLayer t = Layer();
        Component(part).Refusal = "There is no live target to fail.";

        RunSnapshot end = await RunAsync(TestScripts.Script($"- call: {{ action: {part}.crash }}", $"- call: {{ action: {part}.wait, with: {{ timeout: 30 }} }}", "- end:"));

        end.State.Should().Be(StepState.Failed);
        end.Reason.Should().Be("There is no live target to fail.");
        end.Steps.Select(step => step.State).Should().Equal(StepState.Failed, StepState.Skipped, StepState.Skipped);
        Component(part).Watches.Should().BeEmpty();
        Component(part).WaitedAfter.Should().BeEmpty();
    }

    [Fact]
    public async Task TheSpecificationsGraphicsCrashExample_LoadsAndRuns_TheWaitUsingTheCrashsWatch()
    {
        using TestLayer t = Layer();
        _graphics.Recovered = new RecoveryEvidence(IStatus.WebEngineGraphics, 1, 2, 5);

        RunSnapshot end = await RunAsync(GraphicsCrash);

        end.State.Should().Be(StepState.Passed);
        end.Steps.Select(step => step.Command).Should().Equal(
            "diagnostics.show card: message message: Display Graphics System Crash",
            "diagnostics.show card: os",
            "pause seconds: 1",
            "webengine.graphics.crash",
            "webengine.graphics.wait timeout: 30",
            "pause seconds: 1",
            "diagnostics.show card: cpu",
            "pause seconds: 1",
            "application.stop",
            "end");
        _graphics.WaitedAfter.Should().Equal(_graphics.Watches.Should().ContainSingle().Subject);
        _log.Shown.Should().Equal(DiagnosticsCard.Message, DiagnosticsCard.Os, DiagnosticsCard.Cpu);
    }

    [Theory]
    [InlineData(RecoveryWithTones)]
    [InlineData(RecoveryWithoutTones)]
    public void TheSpecificationsWebServerRecoveryExamples_LoadWithTheFixturesOwnWait(string script)
    {
        using TestLayer t = Layer();
        ScriptEngine fixture = ScriptEngine.Create(ActionCatalogue.Create().With(FixtureActions.Wait(new Dictionary<string, Task>(StringComparer.Ordinal) { ["boot-audio-ended"] = Task.CompletedTask })));

        fixture.Load(script).Should().NotBeNull();
    }

    // The test's component for a part, and the other one.
    private ComponentCalls Component(string part) => string.Equals(part, IStatus.WebEngineGraphics, StringComparison.Ordinal) ? _graphics : _server;

    private ComponentCalls Other(string part) => string.Equals(part, IStatus.WebEngineGraphics, StringComparison.Ordinal) ? _server : _graphics;

    // The layer a run's services come from: the two components, the display (drawing at once), the observed clock, the
    // console, a recording and a run control, over the engine's and the script language's own.
    private TestLayer Layer() =>
        TestLookup.Begin(Unfaked.Production)
            .Use(TestComponentDiagnostics.Graphics(_graphics, () => { }))
            .Use(TestComponentDiagnostics.Application(_server))
            .Use(TestDiagnosticsDisplay.Showing(_log))
            .Use(_clock)
            .Use(_console.Console)
            .Use(TestRunRecorder.Create(_log))
            .Use<IRunControl>(new EndControl());

    // Runs the script on its own thread, advancing the fake clock by each timer's due time as the run puts it on; a test
    // may act on a timer instead of advancing past it.
    private async Task<RunSnapshot> RunAsync(string script, Action<TimeSpan>? onTimer = null, CancellationToken stopping = default)
    {
        ScriptProgram program = ScriptEngine.Create().Load(script);
        Task<RunSnapshot> work = Task.Run(() => program.Run(_log.Changed, stopping), CancellationToken.None);
        while (await ObservedClock.NextTimerAsync(_timers.Reader, work).ConfigureAwait(true) is { } due)
        {
            if (onTimer is null)
            {
                _time.Advance(due);
            }
            else
            {
                onTimer(due);
            }
        }

        return await work.ConfigureAwait(true);
    }

    /// <summary>A run control asked to end, doing nothing more.</summary>
    private sealed class EndControl : IRunControl
    {
        public bool EndRequested { get; private set; }

        public void RequestEnd() => EndRequested = true;
    }
}
