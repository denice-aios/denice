// Copyright (c) Denice.ai. All rights reserved.

using System.Threading.Channels;
using Denice.Abstractions.Contracts;
using Denice.Composition;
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
/// The orb's script actions (<see cref="OrbActions"/>): <c>orb.logo</c>, <c>orb.flip</c>, <c>orb.text</c> with its
/// <c>font:</c>, and <c>orb.image</c> ask the orb's display stack for a showing of <c>seconds</c> at a <c>priority</c>
/// (normal when left out; the boot priority is not a script's), leaving a logo's files out for the AAIE mark, and pass once
/// it has finished; a showing the orb refuses fails its step with the orb's reason; <c>orb.clear</c> ends the script's
/// showings that have not ended; <c>orb.camera</c> asks a camera for a zoom as a percentage, at once or over
/// <c>seconds</c>, and asking the locked main camera to move, pan or rotate is refused when the script loads, at the line
/// that asks; and wrong arguments are refused at the Meaning gate. Also the boot settings: a logo's coin
/// file, none for the AAIE mark, from the next start, saved and on the command line.
/// </summary>
public sealed class OrbScriptTests : IDisposable
{
    private readonly ScriptRunLog _log = new();
    private readonly FakeTimeProvider _time = new();
    private readonly RecordingConsole _console = new();
    private readonly Channel<TimeSpan> _timers = Channel.CreateUnbounded<TimeSpan>();
    private readonly List<OrbShowRequest> _asked = [];
    private readonly List<OrbCameraZoom> _zooms = [];
    private TestLayer? _registered;

    public static TheoryData<string, string> Refusals() => new()
    {
        { "{ action: orb.logo, with: { seconds: 1, priority: boot } }", "Line 3: parameter priority: is ambient, normal or alert, not boot." },
        { "{ action: orb.text, with: { text: Hi, seconds: 1 } }", "Line 3: orb.text needs parameter font:." },
        { "{ action: orb.text, with: { text: Hi, font: comic, seconds: 1 } }", "Line 3: parameter font: is noto-sans, opendyslexic, atkinson-hyperlegible-next or lexend, not comic." },
        { "{ action: orb.text, with: { text: \"\", font: lexend, seconds: 1 } }", "Line 3: parameter text: is empty." },
        { "{ action: orb.image, with: { seconds: 1 } }", "Line 3: orb.image needs parameter file:." },
        { "{ action: orb.logo }", "Line 3: orb.logo needs parameter seconds:." },
        { "{ action: orb.logo, with: { seconds: 0 } }", "Line 3: parameter seconds: is a number greater than 0, not 0." },
        { "{ action: orb.logo, with: { seconds: 1, size: big } }", "Line 3: orb.logo takes parameters file:, seconds: and priority:, not size:." },
        { "{ action: orb.clear, with: { all: yes } }", "Line 3: orb.clear takes no parameters, not all:." },
        { "{ action: orb.text, with: { text: Hi, font: lexend, seconds: 1, weight: heavy } }", "Line 3: parameter weight: is regular or bold, not heavy." },
        { "{ action: orb.text, with: { text: Hi, font: lexend, seconds: 1, colour: blue } }", "Line 3: parameter colour: is a colour like \"#6080ff\", not blue." },
        { "{ action: orb.text, with: { text: Hi, font: lexend, seconds: 1, gradient: [ \"#6080ff\" ] } }", "Line 3: parameter gradient: is two colours like [ \"#6080ff\", \"#28e0cc\" ], not a list." },
        { "{ action: orb.text, with: { text: Hi, font: lexend, seconds: 1, colour: \"#6080ff\", gradient: [ \"#6080ff\", \"#28e0cc\" ] } }", "Line 3: parameter gradient: is not given with colour:." },
        { "{ action: orb.camera, with: { camera: main, zoom: 200%, move: [ 0, 0, 10 ] } }", "Line 3: camera main is locked: it never moves." },
        { "{ action: orb.camera, with: { camera: main, zoom: 200%, pan: [ 1, 0, 0 ] } }", "Line 3: camera main is locked: it never pans." },
        { "{ action: orb.camera, with: { camera: main, rotate: [ 0, 90, 0 ] } }", "Line 3: camera main is locked: it never rotates." },
        { "{ action: orb.camera, with: { camera: side, zoom: 200% } }", "Line 3: parameter camera: is main, not side." },
        { "{ action: orb.camera, with: { camera: main } }", "Line 3: orb.camera needs parameter zoom:." },
        { "{ action: orb.camera, with: { camera: main, zoom: 2 } }", "Line 3: parameter zoom: is a percentage greater than 0 like 200%, not 2." },
        { "{ action: orb.camera, with: { camera: main, zoom: 0% } }", "Line 3: parameter zoom: is a percentage greater than 0 like 200%, not 0%." },
        { "{ action: orb.camera, with: { camera: main, zoom: 200%, seconds: 0 } }", "Line 3: parameter seconds: is a number greater than 0, not 0." },
        { "{ action: orb.camera, with: { camera: main, zoom: 200%, tilt: 5 } }", "Line 3: orb.camera takes parameters camera:, zoom:, seconds:, move:, pan: and rotate:, not tilt:." },
    };

    /// <inheritdoc />
    public void Dispose() => _registered?.Dispose();

    [Fact]
    public async Task TheOrbActions_AskTheStackForEachShowing_AndPassOnceItHasFinished()
    {
        using TestLayer t = Layer(TestOrbDisplay.Showing(_asked));

        RunSnapshot end = await RunAsync(TestScripts.Script(
            "- call: { action: orb.logo, with: { seconds: 2 } }",
            "- call: { action: orb.flip, with: { front: a.json, seconds: 1, priority: alert } }",
            "- call: { action: orb.text, with: { text: Hello, font: lexend, seconds: 3, priority: ambient } }",
            "- call: { action: orb.image, with: { file: picture.json, seconds: 0.5 } }",
            "- call: { action: orb.clear }",
            "- end:"));

        end.State.Should().Be(StepState.Passed);
        _asked.Should().Equal(
            new OrbShowRequest(new OrbLogo(null), TimeSpan.FromSeconds(2), OrbPriority.Normal),
            new OrbShowRequest(new OrbLogoFlip(new OrbLogo("a.json"), new OrbLogo(null)), TimeSpan.FromSeconds(1), OrbPriority.Alert),
            new OrbShowRequest(new OrbText("Hello", OrbFont.Lexend), TimeSpan.FromSeconds(3), OrbPriority.Ambient),
            new OrbShowRequest(new OrbImage("picture.json"), TimeSpan.FromSeconds(0.5), OrbPriority.Normal));
        end.Steps.Select(step => step.Stage).Should().Equal("The logo was shown", "The logo flipped", "“Hello” was written", "The image was shown", "The orb is clear", "The recording stopped");
    }

    [Fact]
    public async Task OrbText_TakesAWeight_AndASolidColourOrALeftToRightGradient()
    {
        using TestLayer t = Layer(TestOrbDisplay.Showing(_asked));

        RunSnapshot end = await RunAsync(TestScripts.Script(
            "- call: { action: orb.text, with: { text: \"2027\", font: lexend, weight: bold, gradient: [ \"#6080ff\", \"#28e0cc\" ], seconds: 3 } }",
            "- call: { action: orb.text, with: { text: Hi, font: opendyslexic, colour: \"#FF8000\", seconds: 1 } }",
            "- end:"));

        end.State.Should().Be(StepState.Passed);
        _asked.Select(request => request.Content).Should().Equal(
            new OrbText("2027", OrbFont.Lexend) { Weight = OrbWeight.Bold, Colour = new OrbGradient(new OrbSolidColour(0x60, 0x80, 0xFF), new OrbSolidColour(0x28, 0xE0, 0xCC)) },
            new OrbText("Hi", OrbFont.OpenDyslexic) { Colour = new OrbSolidColour(0xFF, 0x80, 0x00) });
    }

    [Fact]
    public async Task AShowingTheOrbRefuses_FailsItsStep_WithTheOrbsReason()
    {
        using TestLayer t = Layer(TestOrbDisplay.Answering(_asked, (_, _) => Task.FromResult(new OrbShowingResult(OrbShowingEnd.Refused, TimeSpan.Zero, "The orb cannot write 'ש' (U+05E9): Hebrew needs shaping, which the orb does not do."))));

        RunSnapshot end = await RunAsync(TestScripts.Script("- call: { action: orb.text, with: { text: שלום, font: noto-sans, seconds: 1 } }", "- end:"));

        end.Steps[0].State.Should().Be(StepState.Failed);
        end.Steps[0].Reason.Should().Contain("The orb refused it: The orb cannot write 'ש'");
    }

    [Fact]
    public async Task AStepWaitingOnAShowing_HearsBackWhenTheRunStops_AndItsShowingIsCancelled()
    {
        using var stop = new CancellationTokenSource();
        CancellationToken showing = default;
        var never = new TaskCompletionSource<OrbShowingResult>();
        using TestLayer t = Layer(TestOrbDisplay.Answering(_asked, async (_, cancel) =>
        {
            showing = cancel;
            await stop.CancelAsync().ConfigureAwait(false);
            return await never.Task.ConfigureAwait(false);
        }));
        ScriptProgram program = ScriptEngine.Create().Load(TestScripts.Script("- call: { action: orb.logo, with: { seconds: 2 } }", "- end:"));

        Task<RunSnapshot> run = Task.Run(() => program.Run(_log.Changed, stop.Token));
        await ApplicationEndpointTests.Within(run);
        RunSnapshot end = await run;

        end.State.Should().Be(StepState.Stopped, "the step waits on the run's stop as well as the showing, as every script wait does");
        showing.IsCancellationRequested.Should().BeTrue("the run's stop cancels the showing, which the orb then ends");
        never.Task.IsCompleted.Should().BeFalse("the orb never answered");
    }

    [Fact]
    public async Task AStepTheRunStops_CancelsItsShowingItself_BeforeTheStopHasReachedTheShowingsOwnCancellation()
    {
        using var stop = new CancellationTokenSource();
        using var held = new ManualResetEventSlim();
        CancellationToken showing = default;
        CancellationTokenRegistration hold = default;
        Task cancelling = Task.CompletedTask;
        var never = new TaskCompletionSource<OrbShowingResult>();
        using TestLayer t = Layer(TestOrbDisplay.Answering(_asked, (_, cancel) =>
        {
            showing = cancel;

            // A stop's callbacks run newest first. This one is newer than the showing's own linked cancellation, so the
            // stop is held here before it reaches that, while the step's wait, registered after the stop, ends at once.
            hold = stop.Token.Register(() => held.Wait());
            cancelling = stop.CancelAsync();
            return never.Task;
        }));
        ScriptProgram program = ScriptEngine.Create().Load(TestScripts.Script("- call: { action: orb.logo, with: { seconds: 2 } }", "- end:"));

        Task<RunSnapshot> run = Task.Run(() => program.Run(_log.Changed, stop.Token));
        bool cancelledAtStepExit;
        try
        {
            await ApplicationEndpointTests.Within(run);
            cancelledAtStepExit = showing.IsCancellationRequested;
        }
        finally
        {
            // The held callback waits without a limit; it is always released here, before its cancellation is drained.
            held.Set();
            await ApplicationEndpointTests.Within(cancelling);
            await hold.DisposeAsync();
        }

        RunSnapshot end = await run;
        end.State.Should().Be(StepState.Stopped);
        cancelledAtStepExit.Should().BeTrue("the step cancels its showing itself as it ends, before the stop reaches the showing");
        never.Task.IsCompleted.Should().BeFalse("the orb never answered");
    }

    [Fact]
    public void OrbClear_CancelsEveryShowingTheScriptAskedForThatHasNotEnded()
    {
        using TestLayer t = Layer(TestOrbDisplay.Showing(_asked));
        OrbShowings open = ServiceLookup.Get<OrbShowings>();
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        using var ended = new CancellationTokenSource();
        open.Open(first);
        open.Open(second);
        open.Open(ended);
        open.Close(ended);

        open.Clear().Should().Be(2);

        first.IsCancellationRequested.Should().BeTrue();
        second.IsCancellationRequested.Should().BeTrue();
        ended.IsCancellationRequested.Should().BeFalse("it had ended");
        open.Clear().Should().Be(0);
    }

    [Fact]
    public void AShowingWhoseStepIsInterrupted_IsCancelledAndLeavesTheList_SoOrbClearPassesItBy()
    {
        using TestLayer t = Layer(TestOrbDisplay.Showing(_asked));
        OrbShowings open = ServiceLookup.Get<OrbShowings>();
        using var interrupted = new CancellationTokenSource();
        using var waiting = new CancellationTokenSource();
        open.Open(interrupted);
        open.Open(waiting);

        open.Cancel(interrupted);

        interrupted.IsCancellationRequested.Should().BeTrue("its step was interrupted before the orb answered");
        waiting.IsCancellationRequested.Should().BeFalse("only the interrupted showing is cancelled");
        open.Clear().Should().Be(1, "the interrupted showing has left the list");
        waiting.IsCancellationRequested.Should().BeTrue();
    }

    [Fact]
    public async Task OrbCamera_AsksTheMainCameraForAZoom_AsAShareOfTheOriginalSize_AtOnceUnlessGivenSeconds()
    {
        using TestLayer t = Layer(TestOrbDisplay.Showing(_asked));

        RunSnapshot end = await RunAsync(TestScripts.Script(
            "- call: { action: orb.camera, with: { camera: main, zoom: 200% } }",
            "- call: { action: orb.camera, with: { camera: main, zoom: 100%, seconds: 1.5 } }",
            "- call: { action: orb.camera, with: { camera: main, zoom: 362.5% } }",
            "- end:"));

        end.State.Should().Be(StepState.Passed);
        _zooms.Should().Equal(
            new OrbCameraZoom("main", 2, TimeSpan.Zero),
            new OrbCameraZoom("main", 1, TimeSpan.FromSeconds(1.5)),
            new OrbCameraZoom("main", 3.625, TimeSpan.Zero));
        end.Steps.Select(step => step.Stage).Should().Equal("Camera main zoomed to 200%", "Camera main zoomed to 100%", "Camera main zoomed to 362.5%", "The recording stopped");
    }

    [Fact]
    public void OrbCamera_AskingTheLockedMainCameraToMove_IsRefusedAtTheLineThatAsks()
    {
        using TestLayer t = Layer(TestOrbDisplay.Showing(_asked));
        Action load = () => ScriptEngine.Create().Load(TestScripts.Script(
            "- call: { action: orb.camera, with: { camera: main, zoom: 200% } }",
            "- call:",
            "    action: orb.camera",
            "    with:",
            "      camera: main",
            "      zoom: 150%",
            "      rotate: [ 0, 45, 0 ]",
            "- end:"));

        ScriptException error = load.Should().Throw<ScriptException>().Which;

        error.Gate.Should().Be(ScriptGate.Meaning);
        error.Message.Should().Be("Line 9: camera main is locked: it never rotates.");
        _zooms.Should().BeEmpty("a script refused when it loads never runs");
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public void Load_RefusesTheOrbActionsWrongArguments_AtMeaning(string call, string message)
    {
        using TestLayer t = Layer(TestOrbDisplay.Showing(_asked));
        Action load = () => ScriptEngine.Create().Load(TestScripts.Script($"- call: {call}", "- end:"));

        ScriptException error = load.Should().Throw<ScriptException>().Which;

        error.Gate.Should().Be(ScriptGate.Meaning);
        error.Message.Should().Be(message);
    }

    [Fact]
    public void AnActionWhoseMethodDoesNotTakeItsParameters_IsRefused()
    {
        Action wrong = () => ScriptAction.Of("orb.wrong", [ActionParameter.Seconds("seconds")], (string text, CancellationToken stopping) => { }, _ => new StepWords("a", "b"));

        wrong.Should().Throw<ArgumentException>().WithMessage("*does not take its parameters*");
    }

    [Fact]
    public void TheBootSettings_AreALogosCoinFile_NoneForTheAaieMark_FromTheNextStart()
    {
        foreach (Setting<string?> setting in new[] { BootSettings.Logo, BootSettings.FlipTo })
        {
            setting.Parse(string.Empty).Should().Be(new Ok<object?>(null));
            setting.Parse("logos/mine.json").Should().Be(new Ok<object?>("logos/mine.json"));
            setting.DefaultValue.Should().BeNull();
            setting.Timing.Should().Be(SettingTiming.AtStartup);
            setting.Storage.Should().Be(SettingStorage.Local, "it can be set in Settings");
            setting.AllowCLI.Should().BeTrue();
        }

        BootSettings.Logo.Name.Should().Be("boot.logo");
        BootSettings.FlipTo.Name.Should().Be("boot.flipTo");
    }

    // The layer a run's services come from: the script language's own (beneath), then the orb, its cameras, the observed clock, the
    // display, the recording and the console.
    private TestLayer Layer(IOrbDisplay orb)
    {
        _registered = TestLookup.Begin(Unfaked.Fail).Register(Engine.Registration.Register).Register(Scripting.Registration.Register);
        return TestLookup.Begin(Unfaked.Production)
            .Use(orb)
            .Use(TestOrbCameras.Reaching(_zooms))
            .Use(TestDiagnosticsDisplay.Showing(_log))
            .Use<TimeProvider>(ObservedClock.Create(_time, _timers.Writer))
            .Use(TestRunRecorder.Create(_log))
            .Use(_console.Console);
    }

    // Runs the script on its own thread, advancing the fake clock by each timer's due time as the run puts it on.
    private async Task<RunSnapshot> RunAsync(string script)
    {
        ScriptProgram program = ScriptEngine.Create().Load(script);
        Task<RunSnapshot> work = Task.Run(() => program.Run(_log.Changed, CancellationToken.None));
        while (await ObservedClock.NextTimerAsync(_timers.Reader, work).ConfigureAwait(true) is { } due)
        {
            _time.Advance(due);
        }

        return await work.ConfigureAwait(true);
    }
}
