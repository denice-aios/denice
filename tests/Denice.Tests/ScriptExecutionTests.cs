// Copyright (c) Denice.ai. All rights reserved.

using System.Threading.Channels;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Scripting;
using Denice.Scripting.Actions;
using Denice.Scripting.Run;
using Denice.TestHelpers;
using Denice.Tests.Shared;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// A script's execution and how it ends (Diagnostics run control, "Execution: finish the script, then request shutdown"):
/// <c>application.stop</c> records the request and the run's finish asks for the normal shutdown before it waits for the
/// recording, a run that reached its end stays Passed when that shutdown cancels it, a run that fails asks for the shutdown
/// too, and one that neither stops nor fails does not; the same built script runs twice with fresh execution data; the
/// named timing marks (<c>diagnostics.mark</c>, <c>diagnostics.wait</c>); and <c>fixture.wait</c>, which only a test's
/// own action list has. The clock is fake, advanced timer by timer.
/// </summary>
public sealed class ScriptExecutionTests : IDisposable
{
    private readonly ScriptRunLog _log = new();
    private readonly FakeTimeProvider _time = new();
    private readonly RecordingConsole _console = new();
    private readonly Channel<TimeSpan> _timers = Channel.CreateUnbounded<TimeSpan>();
    private readonly List<string> _order = [];
    private readonly List<TimeSpan> _dues = [];
    private readonly TestLayer _registered = TestLookup.Begin(Unfaked.Fail).Register(Engine.Registration.Register).Register(Scripting.Registration.Register);
    private readonly TimeProvider _clock;

    /// <summary>Initializes a new instance of the <see cref="ScriptExecutionTests"/> class, its clock observed timer by timer.</summary>
    public ScriptExecutionTests() => _clock = ObservedClock.Create(_time, _timers.Writer);

    /// <inheritdoc />
    public void Dispose() => _registered.Dispose();

    [Fact]
    public async Task Stop_AsksForTheShutdown_AfterTheEnd_BeforeTheRecordingIsWaitedFor_AndTheRunPasses()
    {
        using TestLayer t = Layer();

        RunSnapshot end = await RunAsync(TestScripts.Script("- call: { action: pause, with: { seconds: 1 } }", "- call: { action: application.stop }", "- end:"));

        end.State.Should().Be(StepState.Passed);
        end.Steps.Select(step => step.State).Should().Equal(StepState.Passed, StepState.Passed, StepState.Passed);
        end.Steps[1].Stage.Should().Be("Denice will close");
        end.Steps[2].Command.Should().Be("end", "the normal end step is still reported");
        _order.Should().Equal("end requested", "recording stopped");
    }

    [Fact]
    public async Task ARunThatReachedItsEnd_StaysPassed_WhenItsOwnShutdownCancelsIt()
    {
        using var stopping = new CancellationTokenSource();
        using TestLayer t = Layer(onEnd: stopping.Cancel);

        RunSnapshot end = await RunAsync(TestScripts.Script("- call: { action: application.stop }", "- end:"), stopping: stopping.Token);

        stopping.IsCancellationRequested.Should().BeTrue("the shutdown cancelled the run's token");
        end.State.Should().Be(StepState.Passed, "the body had reached its end before the shutdown was asked for");
        end.Stage.Should().Be("Run ended; the recording stopped");
    }

    [Fact]
    public async Task ARunCancelledWhileItWorks_IsStopped_AndDoesNotAskForTheShutdown()
    {
        using var stopping = new CancellationTokenSource();
        using TestLayer t = Layer();

        RunSnapshot end = await RunAsync(
            TestScripts.Script("- call: { action: pause, with: { seconds: 5 } }", "- call: { action: application.stop }", "- end:"),
            _ => stopping.Cancel(),
            stopping.Token);

        end.State.Should().Be(StepState.Stopped);
        end.Steps.Select(step => step.State).Should().Equal(StepState.Stopped, StepState.Skipped, StepState.Skipped);
        _order.Should().Equal("recording stopped");
    }

    [Fact]
    public async Task AScriptThatFailsBeforeItsStop_AsksForTheShutdown_BeforeTheRecording_AndKeepsItsFailure()
    {
        using TestLayer t = Layer();

        RunSnapshot end = await RunAsync(TestScripts.Script(
            "- call: { action: diagnostics.wait, with: { since: never-marked, seconds: 1 } }",
            "- call: { action: application.stop }",
            "- end:"));

        end.State.Should().Be(StepState.Failed);
        end.Reason.Should().Be("There is no mark never-marked in this run.");
        end.Steps.Select(step => step.State).Should().Equal(StepState.Failed, StepState.Skipped, StepState.Skipped);
        _order.Should().Equal("end requested", "recording stopped");
    }

    [Fact]
    public async Task AScriptThatEndsWithoutStop_DoesNotAskForTheShutdown()
    {
        using TestLayer t = Layer();

        RunSnapshot end = await RunAsync(TestScripts.Script("- call: { action: pause, with: { seconds: 1 } }", "- end:"));

        end.State.Should().Be(StepState.Passed);
        _order.Should().Equal("recording stopped");
    }

    [Fact]
    public async Task TheSameBuiltScript_RunsTwice_EachTimeAsAFreshExecution()
    {
        var seen = new List<string>();
        var watches = new List<TestWatch>();
        ScriptAction peek = ScriptAction.Of(
            "test.peek",
            (run, stopping) =>
            {
                stopping.ThrowIfCancellationRequested();
                bool marked = true;
                try
                {
                    _ = run.Marked("m");
                }
                catch (Scripting.Values.ScriptStepException)
                {
                    marked = false;
                }

                seen.Add($"{run.Execution} stop={run.StopRequested} marked={marked} watched={run.Watched(IStatus.WebEngineGraphics) is not null}");
                var watch = new TestWatch();
                watches.Add(watch);
                run.Watch(IStatus.WebEngineGraphics, watch);
            },
            new StepWords("Peeking", "Peeked"));
        using TestLayer t = Layer();
        ScriptProgram program = ScriptEngine.Create(TestActions.With(peek)).Load(TestScripts.Script(
            "- call: { action: test.peek }",
            "- call: { action: diagnostics.mark, with: { name: m } }",
            "- call: { action: test.peek }",
            "- call: { action: application.stop }",
            "- end:"));

        RunSnapshot first = await RunAsync(program);
        RunSnapshot second = await RunAsync(program);

        first.State.Should().Be(StepState.Passed);
        second.State.Should().Be(StepState.Passed);
        string[] firstRun = [seen[0][..36], seen[1][..36]];
        string[] secondRun = [seen[2][..36], seen[3][..36]];
        firstRun.Distinct(StringComparer.Ordinal).Should().ContainSingle("one execution runs the whole script");
        secondRun.Distinct(StringComparer.Ordinal).Should().ContainSingle();
        secondRun[0].Should().NotBe(firstRun[0], "each run is a new execution");
        seen.Select(line => line[37..]).Should().Equal(
            "stop=False marked=False watched=False",
            "stop=False marked=True watched=True",
            "stop=False marked=False watched=False",
            "stop=False marked=True watched=True");
        watches.Select(watch => watch.Disposals).Should().Equal([1, 1, 1, 1], "a later watch for the component replaces and disposes the earlier one, and the run's finish disposes the last");
        _order.Should().Equal("end requested", "recording stopped", "end requested", "recording stopped");
    }

    [Fact]
    public void TheInternalRun_IsTheExecutionItsCallerMade_AndThePublicRunMakesAFreshOne()
    {
        var executions = new List<Guid>();
        ScriptAction peek = ScriptAction.Of("test.peek", (run, _) => executions.Add(run.Execution), new StepWords("Peeking", "Peeked"));
        using TestLayer t = Layer();
        ScriptProgram program = ScriptEngine.Create(TestActions.With(peek)).Load(TestScripts.Script("- call: { action: test.peek }", "- end:"));
        var prepared = new Guid("6f1c2a5e-8d3b-4c7a-9e21-0b5d4f3a2c19");

        program.Run(_log.Changed, prepared, CancellationToken.None).State.Should().Be(StepState.Passed);
        program.Run(_log.Changed, CancellationToken.None).State.Should().Be(StepState.Passed);

        executions.Should().HaveCount(2);
        executions[0].Should().Be(prepared, "a fixture's preparation and its script are one execution");
        executions[1].Should().NotBe(prepared, "the public entry always makes a fresh execution");
    }

    [Fact]
    public async Task AFinishedRun_DisposesTheBrowserOperationsItOwns_WhenItFails()
    {
        var owned = new List<TestRelease>();
        ScriptAction own = ScriptAction.Of(
            "test.own",
            (run, _) =>
            {
                var release = new TestRelease();
                owned.Add(release);
                run.OwnBrowser(release);
            },
            new StepWords("Owning", "Owned"));
        using TestLayer t = Layer();
        ScriptProgram program = ScriptEngine.Create(TestActions.With(own)).Load(TestScripts.Script(
            "- call: { action: test.own }",
            "- call: { action: diagnostics.wait, with: { since: nothing, seconds: 1 } }",
            "- end:"));

        RunSnapshot end = await RunAsync(program);

        end.State.Should().Be(StepState.Failed);
        owned.Should().ContainSingle().Which.Disposals.Should().Be(1);
    }

    [Fact]
    public async Task Mark_WritesItsNameAndRunTime_AndWait_WaitsOutWhatIsLeft_ThenReturnsAtOnceWhenItHasPassed()
    {
        using TestLayer t = Layer();
        _ = ServiceLookup.Get<IRunClock>().Milliseconds;
        _time.Advance(TimeSpan.FromMilliseconds(1500));

        RunSnapshot end = await RunAsync(TestScripts.Script(
            "- call: { action: diagnostics.mark, with: { name: measured-audio } }",
            "- call: { action: pause, with: { seconds: 2 } }",
            "- call: { action: diagnostics.wait, with: { since: measured-audio, seconds: 6 } }",
            "- call: { action: diagnostics.wait, with: { since: measured-audio, seconds: 3 } }",
            "- call: { action: diagnostics.mark, with: { name: measured-audio } }",
            "- call: { action: diagnostics.wait, with: { since: measured-audio, seconds: 1 } }",
            "- end:"));

        end.State.Should().Be(StepState.Passed);
        _console.Output.Split('\n').Where(line => line.StartsWith("marker ", StringComparison.Ordinal))
            .Should().Equal("marker name=measured-audio ms=1500", "marker name=measured-audio ms=7500");
        _dues.Should().Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(1)], "the first wait sleeps what is left of six seconds, the one already past does not sleep, and a mark of the same name replaces the first");
        end.Steps[2].Stage.Should().Be("6 seconds after measured-audio passed");
    }

    [Theory]
    [InlineData("- call: { action: diagnostics.mark, with: { name: \"measured audio\" } }", "Line 3: parameter name: is a name of letters, digits, - and ., not measured audio.")]
    [InlineData("- call: { action: diagnostics.mark, with: { name: \"a=b\" } }", "Line 3: parameter name: is a name of letters, digits, - and ., not a=b.")]
    [InlineData("- call: { action: diagnostics.mark, with: { name: \"\" } }", "Line 3: parameter name: is empty.")]
    [InlineData("- call: { action: diagnostics.wait, with: { since: \"m\\\"\", seconds: 1 } }", "Line 3: parameter since: is a name of letters, digits, - and ., not m\".")]
    public void MarkAndWait_RefuseANameThatIsNotPlain_WhenTheScriptLoads(string call, string message)
    {
        using TestLayer t = Layer();

        Action load = () => ScriptEngine.Create().Load(TestScripts.Script(call, "- end:"));

        ScriptException refused = load.Should().Throw<ScriptException>().Which;
        refused.Message.Should().Be(message);
        refused.Gate.Should().Be(ScriptGate.Meaning);
    }

    [Fact]
    public async Task Wait_IsEndedByStoppingTheRun()
    {
        using var stopping = new CancellationTokenSource();
        using TestLayer t = Layer();

        RunSnapshot end = await RunAsync(
            TestScripts.Script("- call: { action: diagnostics.mark, with: { name: m } }", "- call: { action: diagnostics.wait, with: { since: m, seconds: 30 } }", "- end:"),
            _ => stopping.Cancel(),
            stopping.Token);

        end.Steps[1].State.Should().Be(StepState.Stopped);
        end.State.Should().Be(StepState.Stopped);
    }

    [Fact]
    public void TheProductionActionList_RefusesFixtureWait()
    {
        using TestLayer t = Layer();

        Action load = () => ScriptEngine.Create().Load(TestScripts.Script("- call: { action: fixture.wait, with: { name: boot-audio-ended, timeout: 45 } }", "- end:"));

        load.Should().Throw<ScriptException>().WithMessage("Line 3: fixture.wait is not an action.");
    }

    [Fact]
    public void FixtureWait_RefusesATaskTheFixtureDidNotMake_WhenTheScriptLoads()
    {
        using TestLayer t = Layer();

        Action load = () => FixtureEngine(("boot-audio-ended", Task.CompletedTask)).Load(TestScripts.Script("- call: { action: fixture.wait, with: { name: speech-evidence, timeout: 15 } }", "- end:"));

        load.Should().Throw<ScriptException>().WithMessage("Line 3: parameter name: is boot-audio-ended, not speech-evidence.");
    }

    [Theory]
    [InlineData("ended", "45", StepState.Passed, null)]
    [InlineData("broken", "45", StepState.Failed, "The observer lost its page.")]
    [InlineData("never", "2.5", StepState.Failed, "never did not complete within 2.5 seconds.")]
    public async Task FixtureWait_PassesWhenItsTaskCompletes_FailsWithItsFailure_AndFailsWhenItsTimeoutPassesFirst(string name, string timeout, StepState state, string? reason)
    {
        var ended = new TaskCompletionSource();
        using TestLayer t = Layer();
        ScriptEngine engine = FixtureEngine(("ended", ended.Task), ("broken", Task.FromException(new InvalidOperationException("The observer lost its page."))), ("never", new TaskCompletionSource().Task));

        // The ended task completes once the wait is on the clock; the others are left to the clock.
        Action<TimeSpan>? onTimer = string.Equals(name, "ended", StringComparison.Ordinal) ? _ => ended.TrySetResult() : null;
        RunSnapshot end = await RunAsync(engine.Load(TestScripts.Script($"- call: {{ action: fixture.wait, with: {{ name: {name}, timeout: {timeout} }} }}", "- end:")), onTimer);

        end.Steps[0].State.Should().Be(state);
        end.Steps[0].Reason.Should().Be(reason);
        end.State.Should().Be(state);
    }

    [Fact]
    public async Task FixtureWait_IsEndedByStoppingTheRun()
    {
        using var stopping = new CancellationTokenSource();
        using TestLayer t = Layer();
        ScriptEngine engine = FixtureEngine(("never", new TaskCompletionSource().Task));

        RunSnapshot end = await RunAsync(engine.Load(TestScripts.Script("- call: { action: fixture.wait, with: { name: never, timeout: 30 } }", "- end:")), _ => stopping.Cancel(), stopping.Token);

        end.Steps[0].State.Should().Be(StepState.Stopped);
    }

    // The engine over the production list and a fixture's own wait over its tasks.
    private ScriptEngine FixtureEngine(params (string Name, Task Task)[] tasks) =>
        ScriptEngine.Create(TestActions.With(FixtureActions.Wait(tasks.ToDictionary(task => task.Name, task => task.Task, StringComparer.Ordinal), _clock)));

    // The layer a run's services come from: the display (drawing at once), the observed clock, the console, a recording and
    // a run control that write the order they are used in, over the engine's and the script language's own.
    private TestLayer Layer(Action? onEnd = null) =>
        TestLookup.Begin(Unfaked.Production)
            .Use(TestDiagnosticsDisplay.Showing(_log))
            .Use(_clock)
            .Use(_console.Console)
            .Use<IRunRecorder>(new OrderedRecorder(_order))
            .Use<IRunControl>(new OrderedControl(_order, onEnd));

    private Task<RunSnapshot> RunAsync(string script, Action<TimeSpan>? onTimer = null, CancellationToken stopping = default) =>
        RunAsync(ScriptEngine.Create().Load(script), onTimer, stopping);

    // Runs the script on its own thread, advancing the fake clock by each timer's due time as the run puts it on; a test
    // may act on a timer instead of advancing past it.
    private async Task<RunSnapshot> RunAsync(ScriptProgram program, Action<TimeSpan>? onTimer = null, CancellationToken stopping = default)
    {
        Task<RunSnapshot> work = Task.Run(() => program.Run(_log.Changed, stopping), CancellationToken.None);
        while (await ObservedClock.NextTimerAsync(_timers.Reader, work).ConfigureAwait(true) is { } due)
        {
            _dues.Add(due);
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

    /// <summary>A recovery watch that counts its disposals.</summary>
    private sealed class TestWatch : RecoveryWatch
    {
        internal int Disposals { get; private set; }

        protected override void Dispose(bool disposing) => Disposals++;
    }

    /// <summary>What releases an execution's browser operations, counting its disposals.</summary>
    private sealed class TestRelease : IDisposable
    {
        internal int Disposals { get; private set; }

        public void Dispose() => Disposals++;
    }

    /// <summary>A recording that writes when it is told to stop.</summary>
    private sealed class OrderedRecorder(List<string> order) : IRunRecorder
    {
        public Task StopAsync()
        {
            order.Add("recording stopped");
            return Task.CompletedTask;
        }
    }

    /// <summary>A run control that writes when it is asked to end, and then does what the test chose.</summary>
    private sealed class OrderedControl(List<string> order, Action? onEnd) : IRunControl
    {
        public bool EndRequested { get; private set; }

        public void RequestEnd()
        {
            EndRequested = true;
            order.Add("end requested");
            onEnd?.Invoke();
        }
    }
}
