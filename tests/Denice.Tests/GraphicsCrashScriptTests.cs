// Copyright (c) Denice.ai. All rights reserved.

using System.Threading.Channels;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Engine;
using Denice.Scripting;
using Denice.Scripting.Run;
using Denice.Scripting.Values;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// The forced crash of the web engine's graphics as a script runs it (diagnostics/graphics-crash.yaml, the specification's
/// graphics-crash example): the message card, the OS card, the wait for the graphics to be ready with no crash before it
/// (#333: the crash lands only on graphics that are up), the pause, the crash action, whose accepted request has the part
/// report Down through the status door, the matching wait with the crash's watch, during which the part is Up again, then
/// the CPU card, the pause and the application's stop. The status door is the real one; the crash is a test trigger, the
/// graphics' Diagnostics asks it as the desktop's does and answers the wait with the test's evidence, and the clock is fake,
/// advanced timer by timer.
/// </summary>
public sealed class GraphicsCrashScriptTests : IDisposable
{
    private const string Message = "Display Graphics System Crash";

    // diagnostics/graphics-crash.yaml itself, embedded in this assembly (Denice.Tests.csproj), so the tests below run the
    // script CI runs.
    private static readonly string CrashScript = TestScripts.Shipped("graphics-crash.yaml");

    private readonly ScriptRunLog _log = new();
    private readonly FakeTimeProvider _time = new();
    private readonly RecordingConsole _console = new();
    private readonly Channel<TimeSpan> _timers = Channel.CreateUnbounded<TimeSpan>();
    private readonly TimeProvider _clock;
    private readonly ComponentCalls _graphics;
    private TestLayer? _registered;

    // One observed clock for the run and the graphics' waits, so a wait that waits out its timeout puts its timer where
    // RunAsync advances it (as ComponentActionTests does).
    public GraphicsCrashScriptTests()
    {
        _clock = ObservedClock.Create(_time, _timers.Writer);
        _graphics = new ComponentCalls(_clock);
    }

    public static TheoryData<string, string> Refusals() => new()
    {
        { "{ action: diagnostics.show, with: { card: gpu } }", "Line 3: parameter card: is os, cpu or message, not gpu." },
        { "{ action: pause, with: { seconds: three } }", "Line 3: parameter seconds: is a number greater than 0, not three." },
        { "{ action: pause, with: { seconds: 0 } }", "Line 3: parameter seconds: is a number greater than 0, not 0." },
        { "{ action: diagnostics.show, with: { card: message, message: \"\" } }", "Line 3: parameter message: is empty." },
        { "{ action: diagnostics.show, with: { card: os, size: big } }", "Line 3: diagnostics.show takes parameters card: and message:, not size:." },
        { "{ action: webengine.graphics.crash, with: { size: big } }", "Line 3: webengine.graphics.crash takes no parameters, not size:." },
        { "{ action: diagnostics.show }", "Line 3: diagnostics.show needs parameter card:." },
        { "{ action: diagnostics.show, with: { card: message } }", "Line 3: diagnostics.show with card: message needs parameter message:." },
        { "{ action: pause }", "Line 3: pause needs parameter seconds:." },
        { "{ action: diagnostics.show, with: { card: os, message: hello } }", "Line 3: parameter message: is only for diagnostics.show with card: message." },
    };

    /// <inheritdoc />
    public void Dispose() => _registered?.Dispose();

    [Fact]
    public async Task TheCrashScript_ShowsTheMessageThenTheOs_ForcesTheCrash_WaitsForItsRecovery_ThenShowsTheCpu_StopsAndPasses()
    {
        var trigger = TestGraphicsCrashTrigger.Create(_log, () => Report(PartState.Down, "process 2 ended"));
        using TestLayer t = Layer(trigger);
        Report(PartState.Up, "process 2 started");

        // The graphics are Up before the readiness wait, which has no crash before it and changes nothing. The web engine
        // relaunches them after the crash, Up again, while the recovery wait observes their recovery.
        _graphics.Recovering = () =>
        {
            if (_graphics.WaitedAfter[^1] is not null)
            {
                Report(PartState.Up, "process 3 started");
            }
        };
        _graphics.Recovered = new RecoveryEvidence(IStatus.WebEngineGraphics, 1, 2, 5);

        RunSnapshot end = await RunAsync(_ => { });

        Listing(end).Should().Equal(
            "3 Passed",
            "8 Passed",
            "12 Passed",
            "16 Passed",
            "20 Passed",
            "22 Passed",
            "26 Passed",
            "30 Passed",
            "34 Passed",
            "38 Passed",
            "40 Passed");
        end.Steps.Select(step => step.Command).Should().Equal(
            "diagnostics.show card: message message: Display Graphics System Crash",
            "diagnostics.show card: os",
            "webengine.graphics.wait timeout: 30",
            "pause seconds: 1",
            "webengine.graphics.crash",
            "webengine.graphics.wait timeout: 30",
            "pause seconds: 1",
            "diagnostics.show card: cpu",
            "pause seconds: 1",
            "application.stop",
            "end");
        end.State.Should().Be(StepState.Passed);
        _graphics.WaitedAfter.Should().Equal(null, _graphics.Watches.Should().ContainSingle().Subject);
        _log.Shown.Should().Equal(DiagnosticsCard.Message, DiagnosticsCard.Os, DiagnosticsCard.Cpu);
        _log.Messages.Should().Equal(Message);
        _log.Crashes.Should().Be(1);
        StatusLines().Should().Equal(
            "status part=webengine.graphics state=up reason=\"process 2 started\"",
            "status part=webengine.graphics state=down reason=\"process 2 ended\"",
            "status part=webengine.graphics state=up reason=\"process 3 started\"");
    }

    [Fact]
    public async Task TheCrashScript_WhoseGraphicsAreNeverReady_FailsAtTheReadinessWait_AndNeverForcesTheCrash()
    {
        using TestLayer t = Layer(TestGraphicsCrashTrigger.Create(_log, () => Report(PartState.Down, "process 2 ended")));
        _graphics.Missing = "a live graphics process";

        RunSnapshot end = await RunAsync(_ => { });

        end.State.Should().Be(StepState.Failed);
        Listing(end).Should().Equal(
            "3 Passed",
            "8 Passed",
            "12 Failed",
            "16 Skipped",
            "20 Skipped",
            "22 Skipped",
            "26 Skipped",
            "30 Skipped",
            "34 Skipped",
            "38 Skipped",
            "40 Skipped");
        end.Reason.Should().Be("webengine.graphics did not recover within 30 seconds; still missing: a live graphics process");
        _log.Crashes.Should().Be(0, "the crash comes only after the graphics are ready");
        _graphics.Watches.Should().BeEmpty();
        _graphics.WaitedAfter.Should().ContainSingle().Which.Should().BeNull();
    }

    [Fact]
    public async Task TheStageLines_NameThePauseAndTheCrash()
    {
        using TestLayer t = Layer(TestGraphicsCrashTrigger.Create(_log, () => Report(PartState.Down, "ended")));
        Report(PartState.Up, "started");

        RunSnapshot end = await RunAsync(
            TestScripts.Script(
                "- call: { action: pause, with: { seconds: 1 } }",
                "- call: { action: pause, with: { seconds: 0.1 } }",
                "- call: { action: webengine.graphics.crash }",
                $"- call: {{ action: diagnostics.show, with: {{ card: message, message: \"{Message}\" }} }}",
                "- end:"),
            _ => { });

        end.Steps.Select(step => step.Stage).Should().Equal("Paused 1 second", "Paused 0.1 seconds", "The crash was forced", "The message is shown", "The recording stopped");
        _log.Snapshots.SelectMany(snapshot => snapshot.Steps).Select(step => step.Stage).Distinct(StringComparer.Ordinal)
            .Should().Contain(["Pausing 1 second", "Pausing 0.1 seconds", "Forcing a crash of the web engine’s graphics", "Showing the message"]);
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public void Load_RefusesTheNewActionsWrongArguments_AtMeaning(string call, string message)
    {
        using TestLayer t = Layer(TestGraphicsCrashTrigger.Create(_log, () => { }));
        Action load = () => ScriptEngine.Create().Load(TestScripts.Script($"- call: {call}", "- end:"));

        ScriptException error = load.Should().Throw<ScriptException>().Which;

        error.Gate.Should().Be(ScriptGate.Meaning);
        error.Message.Should().Be(message);
    }

    // Each step as "line state".
    private static string[] Listing(RunSnapshot run) => [.. run.Steps.Select(step => $"{step.Line} {step.State}")];

    // A part's report, as the watcher of the web engine's graphics process makes it.
    private static void Report(PartState state, string reason) => ServiceLookup.Get<IStatus>().Report(IStatus.WebEngineGraphics, state, reason);

    // The layer a run's services come from: the real status door and the script's facts read from it (each assembly's own
    // registrations, in a layer of their own, beneath), then the display, the crash and the graphics' Diagnostics that asks
    // for it as the desktop's does, the observed clock, the recording and the console the status lines go to; nothing else.
    private TestLayer Layer(IGraphicsCrashTrigger trigger)
    {
        _registered = TestLookup.Begin(Unfaked.Fail).Register(Engine.Registration.Register).Register(Scripting.Registration.Register);
        return TestLookup.Begin(Unfaked.Production)
            .Use(TestDiagnosticsDisplay.Showing(_log))
            .Use(trigger)
            .Use(TestComponentDiagnostics.Graphics(_graphics, () => ServiceLookup.Get<IGraphicsCrashTrigger>().Request()))
            .Use(_clock)
            .Use(TestRunRecorder.Create(_log))
            .Use(_console.Console);
    }

    private Task<RunSnapshot> RunAsync(Action<TimeSpan> onTimer) => RunAsync(CrashScript, onTimer);

    // Runs the script on its own thread, advancing the fake clock by each timer's due time as the run puts it on.
    private async Task<RunSnapshot> RunAsync(string script, Action<TimeSpan> onTimer)
    {
        ScriptProgram program = ScriptEngine.Create().Load(script);
        Task<RunSnapshot> work = Task.Run(() => program.Run(_log.Changed, CancellationToken.None));
        while (await ObservedClock.NextTimerAsync(_timers.Reader, work).ConfigureAwait(true) is { } due)
        {
            onTimer(due);
            _time.Advance(due);
        }

        return await work.ConfigureAwait(true);
    }

    // The status lines, without their times.
    private string[] StatusLines() =>
        [.. _console.Output.Split('\n').Where(line => line.StartsWith("status ", StringComparison.Ordinal)).Select(line => line[..line.LastIndexOf(" ms=", StringComparison.Ordinal)])];
}
