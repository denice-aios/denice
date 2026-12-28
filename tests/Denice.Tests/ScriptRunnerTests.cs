// Copyright (c) Denice.ai. All rights reserved.

using System.Threading.Channels;
using Denice.Abstractions.Contracts;
using Denice.Scripting;
using Denice.Scripting.Actions;
using Denice.Scripting.Run;
using Denice.Scripting.Values;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// Running a built script: the expression tree, interpreted, on the run's own thread, each step reporting the six
/// states, and the recording always told to stop once in the run's finally, whether the run passed, failed or was
/// stopped. Every one of the 11 constructs runs here. No real clock: entrances finish at once, never, or by the fake
/// clock. The status door, read before each step is drawn, and the run control a failed run asks to end are the real
/// ones, with no part Down.
/// </summary>
public sealed class ScriptRunnerTests : IDisposable
{
    private const string ShowOs = "{ call: { action: diagnostics.show, with: { card: os } } }";
    private const string ShowCpu = "{ call: { action: diagnostics.show, with: { card: cpu } } }";
    private const string Os = "diagnostics.show card: os";
    private const string Cpu = "diagnostics.show card: cpu";

    private readonly ScriptRunLog _log = new();
    private readonly FakeTimeProvider _time = new();
    private readonly TestLayer _registered = TestLookup.Begin(Unfaked.Fail).Register(Engine.Registration.Register).Register(Scripting.Registration.Register);

    public static TheoryData<string, bool> TruthTests() => new()
    {
        { "{ equal: [ { fact: os.type }, macos ] }", true },
        { "{ equal: [ { fact: cores }, 8.0 ] }", true },
        { "{ equal: [ { fact: cores }, \"8\" ] }", false },
        { "{ equal: [ { fact: gpus }, { fact: gpus } ] }", true },
        { "{ equal: [ { equal: [ 1, 1 ] }, true ] }", true },
        { "{ less: [ { fact: cores }, 16 ] }", true },
        { "{ greater: [ { fact: cores }, 16 ] }", false },
        { "{ less: [ apple, banana ] }", true },
        { "{ greater: [ -1.5, -2 ] }", true },
        { "{ and: [ true, { equal: [ 1, 1 ] } ] }", true },
        { "{ and: [ false, { fact: missing } ] }", false },
        { "{ or: [ true, { fact: missing } ] }", true },
        { "{ or: [ false, false, true ] }", true },
        { "{ not: { equal: [ { fact: os.type }, windows ] } }", true },
        { "false", false },
    };

    public static TheoryData<string, string> FailingTests() => new()
    {
        { "{ fact: missing }", $"The fact missing is Unknown: {TestScriptFacts.MissingReason}" },
        { "{ fact: os.type }", "test must be true or false, not macos." },
        { "{ less: [ { fact: os.type }, 4 ] }", "less compares two numbers or two texts, not macos and 4." },
        { "{ greater: [ { fact: gpus }, 4 ] }", "greater compares two numbers or two texts, not a list and 4." },
        { "{ not: { fact: cores } }", "not must be true or false, not 8." },
    };

    public static TheoryData<string, string, string> FailingItems() => new()
    {
        { "{ fact: os.type }", "{ var: gpu }", "in needs a list, not macos." },
        { "{ fact: gpus }", "{ var: gpu.speed }", "gpu has no speed." },
        { "{ fact: gpus }", "{ var: gpu.name.first }", "gpu.name is Apple M2, which has no first." },
        { "{ fact: gpus }", "{ var: gpu }", "test must be true or false, not a record." },
    };

    /// <inheritdoc />
    public void Dispose() => _registered.Dispose();

    [Fact]
    public void YourScript_RunsEveryStepWaitingRunningPassed_InOrder_AndStopsTheRecordingOnce()
    {
        RunSnapshot end = Run(TestScripts.YourScript);

        Listing(end).Should().Equal($"3 {Os} #1 Passed", $"6 {Cpu} #1 Passed", "9 end #1 Passed");
        foreach (int step in Enumerable.Range(0, 3))
        {
            _log.Snapshots.Select(snapshot => snapshot.Steps[step].State).Distinct()
                .Should().Equal(StepState.Waiting, StepState.Running, StepState.Passed);
        }

        FirstWith(0, StepState.Passed).Should().BeLessThan(FirstWith(1, StepState.Running));
        FirstWith(1, StepState.Passed).Should().BeLessThan(FirstWith(2, StepState.Running));
        _log.Snapshots.Select(snapshot => snapshot.Stage).Distinct(StringComparer.Ordinal).Should().Equal(
            "Not started", "Showing the OS", "The OS is shown", "Showing the chip", "The chip is shown", "Stopping the recording", "Run ended; the recording stopped");
        _log.Shown.Should().Equal(DiagnosticsCard.Os, DiagnosticsCard.Cpu);
        _log.Stops.Should().Be(1);
        end.State.Should().Be(StepState.Passed);
        end.Reason.Should().BeNull();
    }

    [Fact]
    public void EachStep_KeepsWhenItStartedAndEnded_OnTheClock_AndAStepNeverReachedKeepsNeither()
    {
        long zero = _time.GetTimestamp();
        IDiagnosticsDisplay display = TestDiagnosticsDisplay.Create(_log, (card, _) =>
        {
            _time.Advance(TimeSpan.FromMilliseconds(card == DiagnosticsCard.Os ? 300 : 500));
            return card == DiagnosticsCard.Cpu ? throw new InvalidOperationException("The screen is gone.") : Task.CompletedTask;
        });

        RunSnapshot end = Run(TestScripts.YourScript, display);

        Milliseconds(zero, end.Steps[0].Started).Should().Be(0);
        Milliseconds(zero, end.Steps[0].Ended).Should().Be(300, "showing the OS took 300 ms");
        Milliseconds(zero, end.Steps[1].Started).Should().Be(300);
        Milliseconds(zero, end.Steps[1].Ended).Should().Be(800, "a step that fails ends too");
        end.Steps[2].Started.Should().BeNull("the end step was skipped");
        end.Steps[2].Ended.Should().BeNull();
    }

    [Fact]
    public void YourScript_StartsWithEveryStepWaiting_AndIsStoppingTheRecordingWhenTheRecordingIsToldToStop()
    {
        Run(TestScripts.YourScript);

        RunSnapshot first = _log.Snapshots[0];
        first.State.Should().Be(StepState.Waiting);
        first.Stage.Should().Be("Not started");
        first.Steps.Should().OnlyContain(step => step.State == StepState.Waiting && step.Stage.Length == 0);
        _log.AtStop!.State.Should().Be(StepState.Running);
        _log.AtStop.Stage.Should().Be("Stopping the recording");
        _log.AtStop.Steps[2].State.Should().Be(StepState.Running);
    }

    [Fact]
    public void EveryStep_IsDrawnRunningOnTheScreen_BeforeItRuns()
    {
        List<int> drawnWhenShown = [];
        IDiagnosticsDisplay display = TestDiagnosticsDisplay.Create(_log, (_, _) =>
        {
            drawnWhenShown.Add(_log.Drawn.Count);
            return Task.CompletedTask;
        });

        Run(TestScripts.YourScript, display);

        _log.Drawn.Select((snapshot, step) => (snapshot.State, snapshot.Steps[step].State)).Should().Equal(
            Enumerable.Repeat((StepState.Running, StepState.Running), 3));
        _log.Drawn.Select(snapshot => snapshot.Stage).Take(2).Should().Equal("Showing the OS", "Showing the chip");
        drawnWhenShown.Should().Equal(1, 2);
    }

    [Fact]
    public void AScreenThatCannotSayItDrewAStep_FailsThatStepWithTheReason_AndTheStepDoesNotRun()
    {
        IDiagnosticsDisplay display = TestDiagnosticsDisplay.Create(_log, (_, _) => Task.CompletedTask, _ => Task.FromException(new InvalidOperationException("The screen is gone.")));

        RunSnapshot end = Run(TestScripts.YourScript, display);

        Listing(end).Should().Equal($"3 {Os} #1 Failed", $"6 {Cpu} #1 Skipped", "9 end #1 Skipped");
        end.Steps[0].Reason.Should().Be("The screen is gone.");
        end.State.Should().Be(StepState.Failed);
        _log.Shown.Should().BeEmpty();
        _log.Stops.Should().Be(1);
    }

    [Fact]
    public void AnActionThatThrows_FailsItsStepWithTheReason_SkipsTheRest_AndStillStopsTheRecording()
    {
        IDiagnosticsDisplay display = TestDiagnosticsDisplay.Create(
            _log,
            (card, _) => card == DiagnosticsCard.Cpu ? throw new InvalidOperationException("The screen is gone.") : Task.CompletedTask);

        RunSnapshot end = Run(TestScripts.YourScript, display);

        Listing(end).Should().Equal($"3 {Os} #1 Passed", $"6 {Cpu} #1 Failed", "9 end #1 Skipped");
        end.Steps[1].Reason.Should().Be("The screen is gone.");
        end.State.Should().Be(StepState.Failed);
        end.Reason.Should().Be("The screen is gone.");
        end.Stage.Should().Be("Run failed; the recording stopped");
        _log.Stops.Should().Be(1);
    }

    [Fact]
    public async Task ACardThatNeverFinishesShowing_FailsItsStepAtTheLimit_OnTheInjectedClock()
    {
        var timers = Channel.CreateUnbounded<TimeSpan>();
        var never = new TaskCompletionSource();
        IDiagnosticsDisplay display = TestDiagnosticsDisplay.Create(_log, (card, _) => card == DiagnosticsCard.Os ? Task.CompletedTask : never.Task);
        using TestLayer t = Layer(display, ObservedClock.Create(_time, timers.Writer), TestRunRecorder.Create(_log));
        ScriptProgram program = ScriptEngine.Create().Load(TestScripts.YourScript);

        Task<RunSnapshot> work = Task.Run(() => program.Run(_log.Changed, CancellationToken.None));
        TimeSpan? limit = await ObservedClock.NextTimerAsync(timers.Reader, work).ConfigureAwait(true);
        limit.Should().Be(TimeSpan.FromSeconds(10));
        _time.Advance(limit!.Value);
        RunSnapshot end = await work.ConfigureAwait(true);

        Listing(end).Should().Equal($"3 {Os} #1 Passed", $"6 {Cpu} #1 Failed", "9 end #1 Skipped");
        end.Steps[1].Reason.Should().Be("The card did not finish showing within 10 seconds.");
        end.State.Should().Be(StepState.Failed);
        _log.Stops.Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStopWhileAStepRuns_OrWhileTheScreenHasNotDrawnIt_StopsThatStep_SkipsTheRest_AndStillStopsTheRecording(bool beforeDrawn)
    {
        using var stop = new CancellationTokenSource();
        var never = new TaskCompletionSource();
        async Task StopAndWait(CancellationToken waiting)
        {
            await stop.CancelAsync().ConfigureAwait(true);
            await using (waiting.Register(() => never.TrySetCanceled(waiting)).ConfigureAwait(true))
            {
                await never.Task.ConfigureAwait(true);
            }
        }

        IDiagnosticsDisplay display = TestDiagnosticsDisplay.Create(
            _log,
            (card, waiting) => beforeDrawn || card == DiagnosticsCard.Os ? Task.CompletedTask : StopAndWait(waiting),
            waiting => beforeDrawn ? StopAndWait(waiting) : Task.CompletedTask);

        RunSnapshot end = Run(TestScripts.YourScript, display, stopping: stop.Token);

        // Stopped before the screen drew it, the step never ran: its card was never asked for.
        int stopped = beforeDrawn ? 0 : 1;
        Listing(end).Should().Equal(
            $"3 {Os} #1 {(beforeDrawn ? StepState.Stopped : StepState.Passed)}",
            $"6 {Cpu} #1 {(beforeDrawn ? StepState.Skipped : StepState.Stopped)}",
            "9 end #1 Skipped");
        end.Steps[stopped].Reason.Should().Be("The run was stopped.");
        end.State.Should().Be(StepState.Stopped);
        end.Stage.Should().Be("Run stopped; the recording stopped");
        _log.Shown.Should().HaveCount(stopped * 2);
        _log.Stops.Should().Be(1);
    }

    [Fact]
    public void AStopBeforeTheFirstStep_RunsNothing_SkipsEveryStep_AndStillStopsTheRecording()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();

        RunSnapshot end = Run(TestScripts.YourScript, stopping: stop.Token);

        Listing(end).Should().Equal($"3 {Os} #1 Skipped", $"6 {Cpu} #1 Skipped", "9 end #1 Skipped");
        end.State.Should().Be(StepState.Stopped);
        _log.Shown.Should().BeEmpty();
        _log.Stops.Should().Be(1);
    }

    [Fact]
    public void ARecordingThatDoesNotStop_FailsTheEndAndTheRun_WithTheReason()
    {
        RunSnapshot end = Run(TestScripts.YourScript, recordingFailure: new IOException("The disk is full."));

        Listing(end).Should().Equal($"3 {Os} #1 Passed", $"6 {Cpu} #1 Passed", "9 end #1 Failed");
        end.Steps[2].Reason.Should().Be("The recording did not stop: The disk is full.");
        end.State.Should().Be(StepState.Failed);
        end.Reason.Should().Be("The recording did not stop: The disk is full.");
        end.Stage.Should().Be("Run failed; the recording did not stop");
    }

    [Fact]
    public void EveryScript_IsCompiledToItsInterpretedForm()
    {
        using TestLayer t = Layer(TestDiagnosticsDisplay.Showing(_log), _time, TestRunRecorder.Create(_log));
        ScriptProgram program = ScriptEngine.Create().Load(TestScripts.YourScript);

        // For a delegate type the interpreter has no run method of its own for, it makes a thunk over its object-array
        // run method, so the interpreted lambda is the target at the end of the chain of delegates.
        object? target = program.Compiled.Target;
        while (target is Delegate inner)
        {
            target = inner.Target;
        }

        target!.GetType().FullName.Should().Be("System.Linq.Expressions.Interpreter.LightLambda");
    }

    [Fact]
    public void EachStep_GetsItsActionsServiceFromTheLookupWhenItRuns_SoNoCompiledScriptHoldsOne()
    {
        // Each lookup of the actions makes a new one, numbered in order, so a step that ran on a service fetched once per run
        // (or held by the compiled script) would share its number with another step.
        var calls = new List<string>();
        int made = 0;
        using TestLayer t = Layer(TestDiagnosticsDisplay.Showing(_log), _time, TestRunRecorder.Create(_log))
            .Each<IDiagnosticsActions>(_ => new StepActions(calls, ++made))
            .Each<IPauseActions>(_ => new StepActions(calls, ++made));
        string script = TestScripts.Script(
            "- call: { action: diagnostics.open }",
            $"- {ShowOs}",
            "- call: { action: pause, with: { seconds: 1 } }",
            $"- {ShowCpu}",
            "- call: { action: pause, with: { seconds: 2 } }",
            "- call: { action: diagnostics.close }",
            "- end:");

        ScriptEngine.Create().Load(script).Run(_log.Changed, CancellationToken.None).State.Should().Be(StepState.Passed);

        calls.Should().Equal("1 open", "2 show Os", "3 pause 1", "4 show Cpu", "5 pause 2", "6 close");
    }

    [Theory]
    [MemberData(nameof(TruthTests))]
    public void If_RunsThenOrElse_ByItsTest_AndSkipsTheOtherBranch(string test, bool holds)
    {
        RunSnapshot end = Run(TestScripts.Script("- if:", $"    test: {test}", $"    then: [ {ShowOs} ]", $"    else: [ {ShowCpu} ]", "- end:"));

        Listing(end).Should().Equal(
            "3 if #1 Passed",
            $"5 {Os} #1 {(holds ? StepState.Passed : StepState.Skipped)}",
            $"6 {Cpu} #1 {(holds ? StepState.Skipped : StepState.Passed)}",
            "7 end #1 Passed");
        _log.Shown.Should().Equal(holds ? DiagnosticsCard.Os : DiagnosticsCard.Cpu);
    }

    [Fact]
    public void If_WithNoElse_RunsNothingWhenItsTestDoesNotHold()
    {
        RunSnapshot end = Run(TestScripts.Script($"- if: {{ test: false, then: [ {ShowOs} ] }}", "- end:"));

        Listing(end).Should().Equal("3 if #1 Passed", $"3 {Os} #1 Skipped", "4 end #1 Passed");
        _log.Shown.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(FailingTests))]
    public void AValueThatCannotBeRead_FailsItsStepWithTheReason(string test, string reason)
    {
        RunSnapshot end = Run(TestScripts.Script("- if:", $"    test: {test}", $"    then: [ {ShowOs} ]", $"    else: [ {ShowCpu} ]", "- end:"));

        Listing(end).Should().Equal("3 if #1 Failed", $"5 {Os} #1 Skipped", $"6 {Cpu} #1 Skipped", "7 end #1 Skipped");
        end.Steps[0].Reason.Should().Be(reason);
        end.Reason.Should().Be(reason);
        _log.Stops.Should().Be(1);
    }

    [Theory]
    [InlineData("{ fact: os.type }", "9", "7", "11")]
    [InlineData("{ fact: cores }", "11", "7", "9")]
    public void Switch_RunsTheMatchingCaseOrTheDefault_AndSkipsTheRest(string on, string ran, string skipped, string alsoSkipped)
    {
        RunSnapshot end = Run(TestScripts.Script(
            "- switch:",
            $"    on: {on}",
            "    cases:",
            "      - match: [ windows, linux ]",
            $"        do: [ {ShowCpu} ]",
            "      - match: [ macos ]",
            $"        do: [ {ShowOs} ]",
            "    default:",
            $"      - {ShowCpu}",
            "- end:"));

        string[] listing = Listing(end);
        listing.Should().HaveCount(5).And.Contain("3 switch #1 Passed", "12 end #1 Passed");
        listing.Should().ContainSingle(line => line.StartsWith(ran + " ", StringComparison.Ordinal) && line.EndsWith("Passed", StringComparison.Ordinal));
        listing.Should().ContainSingle(line => line.StartsWith(skipped + " ", StringComparison.Ordinal) && line.EndsWith("Skipped", StringComparison.Ordinal));
        listing.Should().ContainSingle(line => line.StartsWith(alsoSkipped + " ", StringComparison.Ordinal) && line.EndsWith("Skipped", StringComparison.Ordinal));
    }

    [Fact]
    public void Switch_WithNoMatchAndNoDefault_RunsNothing()
    {
        RunSnapshot end = Run(TestScripts.Script($"- switch: {{ on: {{ fact: cores }}, cases: [ {{ match: [ 1, 2 ], do: [ {ShowOs} ] }} ] }}", "- end:"));

        Listing(end).Should().Equal("3 switch #1 Passed", $"3 {Os} #1 Skipped", "4 end #1 Passed");
        _log.Shown.Should().BeEmpty();
    }

    [Fact]
    public void ForEach_RunsItsStepsOncePerItem_WithTheItemInItsVariable_AndEachTurnIsANewStep()
    {
        RunSnapshot end = Run(TestScripts.Script(
            "- for-each:",
            "    in: { fact: gpus }",
            "    as: gpu",
            "    do:",
            "      - if:",
            "          test: { var: gpu.software }",
            $"          then: [ {ShowCpu} ]",
            "- end:"));

        Listing(end).Should().Equal(
            "3 for-each gpu #1 Passed",
            "7 if #1 Passed",
            $"9 {Cpu} #1 Skipped",
            "7 if #2 Passed",
            $"9 {Cpu} #2 Passed",
            "10 end #1 Passed");
        _log.Shown.Should().Equal(DiagnosticsCard.Cpu);
        _log.Snapshots.Select(snapshot => snapshot.Stage).Should().Contain("Going through each gpu").And.Contain("Every gpu is done");
    }

    [Fact]
    public void ForEach_ABranchTakenOnOneTurnAndNotTheNext_IsSkippedAsANewStepOnTheLaterTurn()
    {
        RunSnapshot end = Run(TestScripts.Script(
            "- for-each:",
            "    in: { fact: gpus }",
            "    as: gpu",
            "    do:",
            "      - if:",
            "          test: { not: { var: gpu.software } }",
            $"          then: [ {ShowCpu} ]",
            "- end:"));

        Listing(end).Should().Equal(
            "3 for-each gpu #1 Passed",
            "7 if #1 Passed",
            $"9 {Cpu} #1 Passed",
            "7 if #2 Passed",
            $"9 {Cpu} #2 Skipped",
            "10 end #1 Passed");
        _log.Shown.Should().Equal(DiagnosticsCard.Cpu);
    }

    [Fact]
    public void ForEach_InsideALoop_GoesThroughTheWholeListEveryTurn()
    {
        using var stop = new CancellationTokenSource();
        IDiagnosticsDisplay display = TestDiagnosticsDisplay.Create(_log, async (_, _) =>
        {
            if (_log.Shown.Count == 4)
            {
                await stop.CancelAsync().ConfigureAwait(true);
            }
        });

        RunSnapshot end = Run(
            TestScripts.Script("- while:", "    test: true", "    do:", $"      - for-each: {{ in: {{ fact: gpus }}, as: gpu, do: [ {ShowOs} ] }}", "- end:"),
            display,
            stopping: stop.Token);

        _log.Shown.Should().HaveCount(4);
        end.Steps.Count(step => string.Equals(step.Command, Os, StringComparison.Ordinal) && step.State == StepState.Passed).Should().Be(4);
        end.State.Should().Be(StepState.Stopped);
    }

    [Theory]
    [MemberData(nameof(FailingItems))]
    public void ForEach_WithAnItemThatCannotBeRead_FailsWithTheReason(string list, string test, string reason)
    {
        RunSnapshot end = Run(TestScripts.Script(
            $"- for-each: {{ in: {list}, as: gpu, do: [ {{ if: {{ test: {test}, then: [ {ShowOs} ] }} }} ] }}",
            "- end:"));

        end.Steps[0].State.Should().Be(StepState.Failed);
        end.Reason.Should().Be(reason);
        end.Steps[^1].State.Should().Be(StepState.Skipped);
    }

    [Fact]
    public void While_WhoseTestDoesNotHold_RunsNoTurn()
    {
        RunSnapshot end = Run(TestScripts.Script($"- while: {{ test: {{ less: [ {{ fact: cores }}, 4 ] }}, do: [ {ShowOs} ] }}", "- end:"));

        Listing(end).Should().Equal("3 while #1 Passed", $"3 {Os} #1 Skipped", "4 end #1 Passed");
    }

    [Fact]
    public void While_RunsTurnAfterTurn_UntilAStopEndsIt()
    {
        using var stop = new CancellationTokenSource();
        IDiagnosticsDisplay display = TestDiagnosticsDisplay.Create(_log, async (_, _) =>
        {
            if (_log.Shown.Count == 3)
            {
                await stop.CancelAsync().ConfigureAwait(true);
            }
        });

        RunSnapshot end = Run(TestScripts.Script("- while:", "    test: true", $"    do: [ {ShowOs} ]", "- end:"), display, stopping: stop.Token);

        Listing(end).Should().Equal("3 while #1 Stopped", $"5 {Os} #1 Passed", $"5 {Os} #2 Passed", $"5 {Os} #3 Passed", "6 end #1 Skipped");
        end.State.Should().Be(StepState.Stopped);
        _log.Stops.Should().Be(1);
    }

    [Fact]
    public void End_InsideALoop_EndsTheRun_AndEveryStepAroundItPasses()
    {
        RunSnapshot end = Run(TestScripts.Script("- while:", "    test: true", "    do:", $"      - {ShowOs}", "      - end:", "- end:"));

        Listing(end).Should().Equal("3 while #1 Passed", $"6 {Os} #1 Passed", "7 end #1 Passed", "8 end #1 Skipped");
        end.State.Should().Be(StepState.Passed);
        end.Stage.Should().Be("Run ended; the recording stopped");
        _log.Stops.Should().Be(1);
    }

    // Each step as "line command #turn state".
    private static string[] Listing(RunSnapshot run) =>
        [.. run.Steps.Select(step => $"{step.Line} {step.Command} #{step.Turn} {step.State}")];

    // The layer a run's services come from: the display, the test's facts, the clock and the recording, over the engine's
    // and the script language's own (the status door, the run control, the execution's identifier).
    private static TestLayer Layer(IDiagnosticsDisplay display, TimeProvider clock, IRunRecorder recorder) =>
        TestLookup.Begin(Unfaked.Production).Use(display).Use<IScriptFacts>(new TestScriptFacts()).Use(clock).Use(recorder);

    private RunSnapshot Run(string script, IDiagnosticsDisplay? display = null, Exception? recordingFailure = null, CancellationToken stopping = default)
    {
        using TestLayer t = Layer(display ?? TestDiagnosticsDisplay.Showing(_log), _time, TestRunRecorder.Create(_log, recordingFailure));
        return ScriptEngine.Create().Load(script).Run(_log.Changed, stopping);
    }

    // A step's moment, in whole milliseconds after the zero; null for a moment it never reached.
    private long? Milliseconds(long zero, long? at) => at is { } moment ? (long)_time.GetElapsedTime(zero, moment).TotalMilliseconds : null;

    // The first snapshot in which a step is in a state.
    private int FirstWith(int step, StepState state) => _log.Snapshots.FindIndex(snapshot => snapshot.Steps[step].State == state);

    // One lookup's Diagnostics or pause actions: each call is written to the shared list with the lookup's number.
    private sealed class StepActions(List<string> calls, int made) : IDiagnosticsActions, IPauseActions
    {
        public void Show(DiagnosticsCard card, string? message, CancellationToken stopping) => calls.Add($"{made} show {card}");

        public void Open(CancellationToken stopping) => calls.Add($"{made} open");

        public void Close(CancellationToken stopping) => calls.Add($"{made} close");

        public void Pause(TimeSpan time, CancellationToken stopping) => calls.Add($"{made} pause {time.Seconds}");
    }
}
