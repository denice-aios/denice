// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Engine;
using Denice.Scripting;
using Denice.Scripting.Actions;
using Denice.Scripting.Run;
using Denice.Scripting.Values;
using Denice.TestHelpers;
using Denice.Tests.Shared;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// The shared Degraded state and a step's drawing wait (Diagnostics run control, "Status: release a drawing wait when a
/// part reports Down" and "Use the shared Degraded state for display waiting"): the status door's wait for any part Down
/// completes at once when one is, on any Down report even when Up follows before it runs, and is removed when cancelled;
/// with no part Down a step is drawn before it runs; a part already Down skips the drawing wait; a part going Down during
/// it releases it; one part recovering while another is Down keeps skipping it, and once every part is back the next
/// steps are drawn again; with no part Down a drawing that fails fails the step; snapshots are published throughout, and
/// no waiter is left behind. <c>system.degraded</c> reads the door's own answer. The status door is the real one.
/// </summary>
public sealed class DegradedDrawingTests : IDisposable
{
    private readonly ScriptRunLog _log = new();
    private readonly List<string> _ran = [];
    private readonly TestLayer _registered = TestLookup.Begin(Unfaked.Fail).Register(Engine.Registration.Register).Register(Scripting.Registration.Register);
    private readonly List<TaskCompletionSource> _drawings = [];
    private readonly Lock _gate = new();
    private Action<string> _onStep = _ => { };

    /// <inheritdoc />
    public void Dispose() => _registered.Dispose();

    [Fact]
    public async Task TheWaitForDown_CompletesAtOnceWhenAPartIsDown()
    {
        using TestLayer t = Layer();
        Report(IStatus.WebServerApplication, PartState.Down);

        Task down = ServiceLookup.Get<IStatus>().WhenAnyDownAsync(CancellationToken.None);

        down.IsCompletedSuccessfully.Should().BeTrue();
        ServiceLookup.Get<PartStatus>().Waiting.Should().Be(0);
        await down;
    }

    [Fact]
    public async Task ADownReport_CompletesEveryWait_EvenWhenUpFollowsBeforeTheyRun_AndKeepsNone()
    {
        using TestLayer t = Layer();
        Report(IStatus.WebEngineGraphics, PartState.Up);
        Task first = ServiceLookup.Get<IStatus>().WhenAnyDownAsync(CancellationToken.None);
        Task second = ServiceLookup.Get<IStatus>().WhenAnyDownAsync(CancellationToken.None);
        ServiceLookup.Get<PartStatus>().Waiting.Should().Be(2);

        Report(IStatus.WebEngineGraphics, PartState.Down);
        Report(IStatus.WebEngineGraphics, PartState.Up);

        await Task.WhenAll(first, second);
        ServiceLookup.Get<IStatus>().AnyDown.Should().BeFalse("the part is Up again; the waits still saw it go Down");
        ServiceLookup.Get<PartStatus>().Waiting.Should().Be(0);
    }

    [Fact]
    public async Task ACancelledWait_IsRemoved_AndAnUpReportCompletesNothing()
    {
        using TestLayer t = Layer();
        using var stopping = new CancellationTokenSource();
        Task down = ServiceLookup.Get<IStatus>().WhenAnyDownAsync(stopping.Token);
        Report(IStatus.WebEngineGraphics, PartState.Up);
        down.IsCompleted.Should().BeFalse();

        await stopping.CancelAsync();

        Func<Task> waiting = () => down;
        await waiting.Should().ThrowAsync<OperationCanceledException>().ConfigureAwait(true);
        ServiceLookup.Get<PartStatus>().Waiting.Should().Be(0);
        Task already = ServiceLookup.Get<IStatus>().WhenAnyDownAsync(stopping.Token);
        already.IsCanceled.Should().BeTrue("a wait asked for with a cancelled token is never put in place");
        ServiceLookup.Get<PartStatus>().Waiting.Should().Be(0);
    }

    [Fact]
    public async Task WithNoPartDown_EachStepIsDrawnBeforeItRuns()
    {
        using TestLayer t = Layer();

        Task<RunSnapshot> run = RunAsync("first", "second");
        await DrawingAsked(1);
        _ran.Should().BeEmpty("the first step waits until the screen has drawn it");
        Draw(0);
        await DrawingAsked(2);
        _ran.Should().Equal("first");
        Draw(1);
        await DrawingAsked(3);
        Draw(2);
        RunSnapshot end = await run;

        end.State.Should().Be(StepState.Passed);
        _ran.Should().Equal("first", "second");
        ServiceLookup.Get<PartStatus>().Waiting.Should().Be(0);
    }

    [Fact]
    public async Task APartAlreadyDown_SkipsTheDrawingWait_AndTheStepsAreStillPublished()
    {
        using TestLayer t = Layer();
        Report(IStatus.WebEngineGraphics, PartState.Down);

        RunSnapshot end = await RunAsync("first", "second");

        end.State.Should().Be(StepState.Passed);
        _ran.Should().Equal("first", "second");
        _log.Drawn.Should().BeEmpty("no drawing is asked for while a part is Down");
        _log.Snapshots.Select(snapshot => snapshot.Steps[0].State).Should().Contain(StepState.Running, "each step is still recorded and published Running");
        _log.Snapshots.Select(snapshot => snapshot.Steps[1].State).Should().Contain(StepState.Running);
        ServiceLookup.Get<PartStatus>().Waiting.Should().Be(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APartGoingDownDuringTheDrawingWait_ReleasesIt_EvenWhenItIsUpAgainAtOnce(bool upAgain)
    {
        using TestLayer t = Layer();

        Task<RunSnapshot> run = RunAsync("first");
        await DrawingAsked(1);
        Report(IStatus.WebServerApplication, PartState.Down);
        if (upAgain)
        {
            Report(IStatus.WebServerApplication, PartState.Up);

            // No part is Down any more: the end step is drawn before it runs.
            await DrawingAsked(2);
            Draw(1);
        }

        RunSnapshot end = await run;

        end.State.Should().Be(StepState.Passed);
        _ran.Should().Equal("first");
        Func<Task> drawing = () => _drawings[0].Task;
        await drawing.Should().ThrowAsync<OperationCanceledException>("the unused drawing wait is cancelled; that is not the run being stopped").ConfigureAwait(true);
        ServiceLookup.Get<PartStatus>().Waiting.Should().Be(0);
    }

    [Fact]
    public async Task OnePartRecoveringWhileAnotherIsDown_KeepsSkipping_AndOnceAllAreUp_TheNextStepIsDrawnAgain()
    {
        using TestLayer t = Layer();
        Report(IStatus.WebEngineGraphics, PartState.Down);
        Report(IStatus.WebServerApplication, PartState.Down);
        _onStep = step =>
        {
            if (string.Equals(step, "first", StringComparison.Ordinal))
            {
                Report(IStatus.WebEngineGraphics, PartState.Up);
            }
            else if (string.Equals(step, "second", StringComparison.Ordinal))
            {
                Report(IStatus.WebServerApplication, PartState.Up);
            }
        };

        Task<RunSnapshot> run = RunAsync("first", "second", "third");
        await DrawingAsked(1);
        _ran.Should().Equal(["first", "second"], "the second step ran without a drawing while the web server was still Down");
        _log.Drawn[0].Steps[2].State.Should().Be(StepState.Running, "the drawing asked for is the third step's, once no part is Down");
        Draw(0);
        await DrawingAsked(2);
        Draw(1);
        RunSnapshot end = await run;

        end.State.Should().Be(StepState.Passed);
        _ran.Should().Equal("first", "second", "third");
        ServiceLookup.Get<PartStatus>().Waiting.Should().Be(0);
    }

    [Fact]
    public async Task WithNoPartDown_ADrawingThatFails_FailsTheStep()
    {
        using TestLayer t = Layer(_ => Task.FromException(new TimeoutException("The page did not come back within 15 s to show the step.")));

        RunSnapshot end = await RunAsync("first");

        end.State.Should().Be(StepState.Failed);
        end.Steps[0].Reason.Should().Be("The page did not come back within 15 s to show the step.");
        _ran.Should().BeEmpty();
        ServiceLookup.Get<PartStatus>().Waiting.Should().Be(0);
    }

    [Fact]
    public void SystemDegraded_ReadsTheDoorsOwnAnswer()
    {
        using TestLayer t = Layer();
        IScriptFacts facts = ServiceLookup.Get<IScriptFacts>();

        facts.Knows("system.degraded").Should().BeTrue();
        facts.Knows(IStatus.WebServerApplication).Should().BeTrue();
        facts.Knows(IStatus.WebEnginePage).Should().BeTrue();
        Degraded(facts).Should().Be("false");
        Report(IStatus.WebEnginePage, PartState.Down);
        Degraded(facts).Should().Be("true");
        Report(IStatus.WebEnginePage, PartState.Up);
        Degraded(facts).Should().Be("false");
        FactReading.ValueOf(facts.Read(IStatus.WebEnginePage), IStatus.WebEnginePage).ToString().Should().Be("up", "each part's own fact keeps its value");
    }

    private static string Degraded(IScriptFacts facts) => FactReading.ValueOf(facts.Read("system.degraded"), "system.degraded").ToString();

    private static void Report(string part, PartState state) => ServiceLookup.Get<IStatus>().Report(part, state, "test");

    // The layer a run's services come from: a display whose drawings the test answers (or what the test chose), a fake
    // clock, the console and the recording, over the engine's and the script language's own.
    private TestLayer Layer(Func<CancellationToken, Task>? drawn = null) =>
        TestLookup.Begin(Unfaked.Production)
            .Use(TestDiagnosticsDisplay.Create(_log, (_, _) => Task.CompletedTask, drawn ?? Drawing))
            .Use<TimeProvider>(new FakeTimeProvider())
            .Use(new RecordingConsole().Console)
            .Use(TestRunRecorder.Create(_log));

    // A drawing the test answers, cancelled with its wait.
    private Task Drawing(CancellationToken cancellation)
    {
        var drawing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = cancellation.Register(() => drawing.TrySetCanceled(cancellation));
        lock (_gate)
        {
            _drawings.Add(drawing);
        }

        return drawing.Task;
    }

    private void Draw(int index) => _drawings[index].SetResult();

    private async Task DrawingAsked(int count)
    {
        while (true)
        {
            lock (_gate)
            {
                if (_drawings.Count >= count)
                {
                    return;
                }
            }

            await Task.Yield();
        }
    }

    // Runs a script of one test step per name, then end, on its own thread.
    private Task<RunSnapshot> RunAsync(params string[] steps)
    {
        ScriptAction step = ScriptAction.Of<string>(
            "test.step",
            ActionParameter.Text("name"),
            (name, _) =>
            {
                _ran.Add(name);
                _onStep(name);
            },
            name => new StepWords($"Doing {name}", $"Did {name}"));
        ScriptProgram program = ScriptEngine.Create(TestActions.With(step))
            .Load(TestScripts.Script([.. steps.Select(name => $"- call: {{ action: test.step, with: {{ name: {name} }} }}"), "- end:"]));
        return Task.Run(() => program.Run(_log.Changed, CancellationToken.None), CancellationToken.None);
    }
}
