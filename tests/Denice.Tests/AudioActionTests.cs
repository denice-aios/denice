// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Scripting;
using Denice.Scripting.Run;
using Denice.TestHelpers;
using Denice.Tests.Shared;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// The browser's sound and marker actions (Diagnostics run control, "Exact audio, speech and browser API definitions"):
/// <c>diagnostics.audio.tone</c>, <c>diagnostics.audio.sequence</c>, <c>diagnostics.audio.close</c> and
/// <c>diagnostics.sync-marker</c> read their typed requests when the script loads, refusing every field, value and
/// placement the specification refuses with its YAML path and line; each runs the browser's operation for this execution,
/// which then owns its browser operations until the run finishes and is released exactly once, whether it passed, failed or
/// was stopped; a failed or timed-out operation fails its step and a stop stops it; and the specification's audio and marker
/// examples load through the engine, with the fixtures' own wait.
/// </summary>
public sealed class AudioActionTests : IDisposable
{
    private const string Tone = "- call: { action: diagnostics.audio.tone, with: { name: before, frequencyHz: 440, seconds: 1, level: 0.25, channel: both, timeout: 5 } }";

    private const string LinuxRamp = """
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
              name: ramp-measurement
        - call:
            action: diagnostics.audio.sequence
            with:
              name: ramps
              context: ramps
              open: true
              keepOpen: false
              segments:
              - name: lead
                waveform: ramp
                offset: 0.1
                seconds: 0.4
                level: 0.5
                channel: left
              - name: after-silence
                waveform: ramp
                offset: 2.5
                seconds: 0.4
                level: 0.5
                channel: left
              - name: tail
                waveform: ramp
                offset: 3.2
                seconds: 0.4
                level: 0.5
                channel: left
              timeout: 6
        - call:
            action: diagnostics.wait
            with:
              since: ramp-measurement
              seconds: 10
        - call:
            action: application.stop
        - end:
        """;

    private const string ScreenSlice = """
        language: denice-script/1
        run:
        - call:
            action: pause
            with:
              seconds: 17
        - call:
            action: fixture.wait
            with:
              name: screen-observations
              timeout: 30
        - call:
            action: diagnostics.sync-marker
            with:
              name: screen-sync
              timeout: 10
        - call:
            action: application.stop
        - end:
        """;

    // The Linux prepared and cold AudioContext examples: the same script, the first measured sequence reusing the prepared
    // context (open: false) or opening its own (open: true).
    private const string Warmup = """
        language: denice-script/1
        run:
        - call:
            action: fixture.wait
            with:
              name: boot-audio-ended
              timeout: 45
        - call:
            action: diagnostics.audio.sequence
            with:
              name: first-measured
              context: first
              open: OPEN
              keepOpen: true
              segments:
              - name: first
                waveform: ramp
                offset: 0.1
                seconds: 0.4
                level: 0.5
                channel: left
              - name: after-silence
                waveform: ramp
                offset: 2.5
                seconds: 0.4
                level: 0.5
                channel: left
              - name: tail
                waveform: ramp
                offset: 3.2
                seconds: 0.4
                level: 0.5
                channel: left
              timeout: 6
        - call:
            action: diagnostics.wait
            with:
              since: first-measured.started
              seconds: 4
        - call:
            action: diagnostics.audio.close
            with:
              context: first
              timeout: 6
        - call:
            action: diagnostics.wait
            with:
              since: first-measured.started
              seconds: 20
        - call:
            action: diagnostics.audio.sequence
            with:
              name: fresh-measured
              context: fresh
              open: true
              keepOpen: true
              segments:
              - name: fresh
                waveform: ramp
                offset: 0.1
                seconds: 0.4
                level: 0.5
                channel: left
              - name: sustained
                waveform: ramp
                offset: 1
                seconds: 10
                level: 0.5
                channel: left
              - name: after-idle
                waveform: ramp
                offset: 17
                seconds: 0.4
                level: 0.5
                channel: left
              timeout: 24
        - call:
            action: pause
            with:
              seconds: 0.2
        - call:
            action: diagnostics.audio.close
            with:
              context: fresh
              timeout: 6
        - call:
            action: application.stop
        - end:
        """;

    private readonly ScriptRunLog _log = new();
    private readonly BrowserCalls _browser = new();
    private readonly List<string> _order = [];
    private readonly TestLayer _registered = TestLookup.Begin(Unfaked.Fail).Register(Engine.Registration.Register).Register(Scripting.Registration.Register);

    public static TheoryData<string, string> Refusals() => new()
    {
        { "- call: { action: diagnostics.audio.tone, with: { name: a, frequencyHz: 440, seconds: 1, level: 0.25, channel: both } }", "Line 3: diagnostics.audio.tone needs parameter timeout:." },
        { "- call: { action: diagnostics.audio.tone, with: { name: a, frequencyHz: 440, seconds: 1, level: 0.25, channel: both, timeout: 5, colour: red } }", "Line 3: diagnostics.audio.tone takes parameters name:, frequencyHz:, seconds:, level:, channel: and timeout:, not colour:." },
        { "- call: { action: diagnostics.audio.tone, with: { name: a, frequencyHz: 440, seconds: 1, level: 0, channel: both, timeout: 5 } }", "Line 3: parameter level: is a number greater than 0 and at most 1, not 0." },
        { "- call: { action: diagnostics.audio.tone, with: { name: a, frequencyHz: 440, seconds: 1, level: 1.5, channel: both, timeout: 5 } }", "Line 3: parameter level: is a number greater than 0 and at most 1, not 1.5." },
        { "- call: { action: diagnostics.audio.tone, with: { name: a, frequencyHz: 24000, seconds: 1, level: 0.25, channel: both, timeout: 5 } }", "Line 3: parameter frequencyHz: is a number greater than 0 and below 24000, not 24000." },
        { "- call: { action: diagnostics.audio.tone, with: { name: a, frequencyHz: 0, seconds: 1, level: 0.25, channel: both, timeout: 5 } }", "Line 3: parameter frequencyHz: is a number greater than 0 and below 24000, not 0." },
        { "- call: { action: diagnostics.audio.tone, with: { name: a, frequencyHz: \"440\", seconds: 1, level: 0.25, channel: both, timeout: 5 } }", "Line 3: parameter frequencyHz: is a number greater than 0 and below 24000, not 440." },
        { "- call: { action: diagnostics.audio.tone, with: { name: a, frequencyHz: 440, seconds: 0, level: 0.25, channel: both, timeout: 5 } }", "Line 3: parameter seconds: is a number greater than 0, not 0." },
        { "- call: { action: diagnostics.audio.tone, with: { name: a, frequencyHz: 440, seconds: 1, level: 0.25, channel: middle, timeout: 5 } }", "Line 3: parameter channel: is left, right or both, not middle." },
        { "- call: { action: diagnostics.audio.tone, with: { name: a, frequencyHz: 440, seconds: 1, level: 0.25, channel: both, timeout: -1 } }", "Line 3: parameter timeout: is a number greater than 0, not -1." },
        { "- call: { action: diagnostics.audio.tone, with: { name: \"\", frequencyHz: 440, seconds: 1, level: 0.25, channel: both, timeout: 5 } }", "Line 3: parameter name: is empty." },
        { "- call: { action: diagnostics.audio.close, with: { context: first } }", "Line 3: diagnostics.audio.close needs parameter timeout:." },
        { "- call: { action: diagnostics.audio.close, with: { context: first, timeout: 0 } }", "Line 3: parameter timeout: is a number greater than 0, not 0." },
        { "- call: { action: diagnostics.sync-marker, with: { name: sync } }", "Line 3: diagnostics.sync-marker needs parameter timeout:." },
        { "- call: { action: diagnostics.sync-marker, with: { name: sync, timeout: 10, tone: 3000 } }", "Line 3: diagnostics.sync-marker takes parameters name: and timeout:, not tone:." },
        { "- call: { action: diagnostics.audio.tone, with: { name: \"the tone\", frequencyHz: 440, seconds: 1, level: 0.25, channel: both, timeout: 5 } }", "Line 3: parameter name: is a name of letters, digits, - and ., not the tone." },
        { "- call: { action: diagnostics.audio.close, with: { context: \"first=1\", timeout: 6 } }", "Line 3: parameter context: is a name of letters, digits, - and ., not first=1." },
        { "- call: { action: diagnostics.sync-marker, with: { name: \"screen_sync\", timeout: 10 } }", "Line 3: parameter name: is a name of letters, digits, - and ., not screen_sync." },
    };

    public static TheoryData<string[], string[], string> SequenceRefusals() => new()
    {
        { ["open: yes", "keepOpen: false"], [Ramp("lead", "0.1")], "Line 8: parameter open: is true or false, not yes." },
        { ["open: true", "keepOpen: 1"], [Ramp("lead", "0.1")], "Line 9: parameter keepOpen: is true or false, not 1." },
        { ["open: true", "keepOpen: false"], [], "Line 10: parameter segments: needs at least one segment." },
        { ["open: true", "keepOpen: false"], [Ramp("lead", "0.1"), Ramp("tail", "3.2"), Ramp("lead", "2.5")], "Line 13: parameter segments[2].name: repeats lead, the name of segments[0]." },
        { ["open: true", "keepOpen: false"], [Ramp("lead", "-0.1")], "Line 11: parameter segments[0].offset: is a number of 0 or more, not -0.1." },
        { ["open: true", "keepOpen: false"], ["- { name: lead, waveform: ramp, offset: 0.1, seconds: 0.4, level: 0.5, channel: left, frequencyHz: 440 }"], "Line 11: parameter segments[0].frequencyHz: is only for waveform: sine." },
        { ["open: true", "keepOpen: false"], ["- { name: lead, waveform: sine, offset: 0.1, seconds: 0.4, level: 0.5, channel: left }"], "Line 11: parameter segments[0]: needs frequencyHz: with waveform: sine." },
        { ["open: true", "keepOpen: false"], ["- { name: lead, waveform: sine, offset: 0.1, seconds: 0.4, level: 0.5, channel: left, frequencyHz: 30000 }"], "Line 11: parameter segments[0].frequencyHz: is a number greater than 0 and below 24000, not 30000." },
        { ["open: true", "keepOpen: false"], ["- { name: lead, waveform: square, offset: 0.1, seconds: 0.4, level: 0.5, channel: left }"], "Line 11: parameter segments[0].waveform: is ramp or sine, not square." },
        { ["open: true", "keepOpen: false"], ["- { name: lead, waveform: ramp, offset: 0.1, seconds: 0.4, level: 0.5, channel: left, loop: true }"], "Line 11: parameter segments[0]: takes name:, waveform:, offset:, seconds:, level:, channel: and frequencyHz:, not loop:." },
        { ["open: true", "keepOpen: false"], ["- { name: lead, waveform: ramp, seconds: 0.4, level: 0.5, channel: left }"], "Line 11: parameter segments[0]: needs offset:." },
        { ["open: true", "keepOpen: false"], ["- { name: lead, waveform: ramp, offset: 0.1, seconds: 0.4, level: 2, channel: left }"], "Line 11: parameter segments[0].level: is a number greater than 0 and at most 1, not 2." },
        { ["open: true", "keepOpen: false"], ["- lead"], "Line 11: parameter segments[0]: is a record, not lead." },
        { ["open: true", "keepOpen: false"], [Ramp("\"the lead\"", "0.1")], "Line 11: parameter segments[0].name: is a name of letters, digits, - and ., not the lead." },
    };

    // The specification's audio and marker examples, each with the fixture task its fixture.wait names and that call's line.
    public static TheoryData<string, string, int> Examples() => new()
    {
        { LinuxRamp, "boot-audio-ended", 4 },
        { ScreenSlice, "screen-observations", 8 },
        { Warmup.Replace("OPEN", "false", StringComparison.Ordinal), "boot-audio-ended", 4 },
        { Warmup.Replace("OPEN", "true", StringComparison.Ordinal), "boot-audio-ended", 4 },
    };

    /// <inheritdoc />
    public void Dispose() => _registered.Dispose();

    [Fact]
    public void Tone_RunsTheBrowsersToneForThisExecution_WithTheTypedTone_AndTheRunReleasesItOnce()
    {
        using TestLayer t = Layer();

        RunSnapshot end = Run(TestScripts.Script(Tone, "- end:"));

        end.State.Should().Be(StepState.Passed);
        end.Steps[0].Stage.Should().Be("The tone before played");
        ToneSpec tone = _browser.Tones.Should().ContainSingle().Subject;
        tone.Should().Be(new ToneSpec("before", 440, TimeSpan.FromSeconds(1), 0.25, AudioChannel.Both, TimeSpan.FromSeconds(5)));
        _browser.Calls.Should().Equal($"tone {_browser.Executions[0]}", $"release {_browser.Executions[0]}");
    }

    [Fact]
    public void Sequence_ReadsEverySegment_AsTypedData_RampsWithoutAFrequency_AndSinesWithOne()
    {
        using TestLayer t = Layer();

        RunSnapshot end = Run(SequenceScript(
            ["open: false", "keepOpen: true"],
            [Ramp("first", "0"), "- { name: hum, waveform: sine, offset: 17, seconds: 10, level: 1, channel: right, frequencyHz: 23999.5 }"]));

        end.State.Should().Be(StepState.Passed);
        AudioSequence sequence = _browser.Sequences.Should().ContainSingle().Subject;
        (sequence.Name, sequence.Context, sequence.Open, sequence.KeepOpen, sequence.Timeout).Should().Be(("measured", "first", false, true, TimeSpan.FromSeconds(6)));
        sequence.Segments.Should().Equal(
            new AudioSegment("first", AudioWaveform.Ramp, TimeSpan.Zero, TimeSpan.FromSeconds(0.4), 0.5, AudioChannel.Left, null),
            new AudioSegment("hum", AudioWaveform.Sine, TimeSpan.FromSeconds(17), TimeSpan.FromSeconds(10), 1, AudioChannel.Right, 23999.5));
    }

    [Theory]
    [InlineData("name: \"first measured\"", "context: first", "Line 6: parameter name: is a name of letters, digits, - and ., not first measured.")]
    [InlineData("name: measured", "context: \"first/1\"", "Line 7: parameter context: is a name of letters, digits, - and ., not first/1.")]
    public void Sequence_RefusesANameOrContextThatIsNotPlain_WhenTheScriptLoads(string name, string context, string message)
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        string script = SequenceScript(["open: true", "keepOpen: false"], [Ramp("lead", "0.1")])
            .Replace("name: measured", name, StringComparison.Ordinal)
            .Replace("context: first", context, StringComparison.Ordinal);

        Action load = () => ScriptEngine.Create().Load(script);

        ScriptException refused = load.Should().Throw<ScriptException>().Which;
        refused.Message.Should().Be(message);
        refused.Gate.Should().Be(ScriptGate.Meaning);
    }

    [Fact]
    public void Sequence_StoresTheMarkNameStarted_AsItSendsTheSequence_WithDiagnosticsMarksLine_AndAWaitCountsFromIt()
    {
        var console = new RecordingConsole();
        using TestLayer t = Layer().Use(console.Console);
        _browser.Outcome = _ =>
        {
            _browser.Calls.Add("marks then " + string.Join(" ", console.Output.Split('\n').Where(line => line.StartsWith("marker ", StringComparison.Ordinal)).Select(line => line.Split(' ')[1])));
            return Task.CompletedTask;
        };

        RunSnapshot end = Run(TestScripts.Script(
            "- call: { action: diagnostics.audio.sequence, with: { name: first-measured, context: first, open: true, keepOpen: true, segments: [ { name: first, waveform: ramp, offset: 0.1, seconds: 0.4, level: 0.5, channel: left } ], timeout: 6 } }",
            "- call: { action: diagnostics.wait, with: { since: first-measured.started, seconds: 0.000001 } }",
            "- end:"));

        end.State.Should().Be(StepState.Passed);
        Guid execution = _browser.Executions[0];
        _browser.Calls.Should().Equal($"sequence {execution}", "marks then name=first-measured.started", $"release {execution}");
        console.Output.Split('\n').Where(line => line.StartsWith("marker ", StringComparison.Ordinal)).Should().ContainSingle()
            .Which.Should().MatchRegex("^marker name=first-measured.started ms=[0-9]+$");
    }

    [Fact]
    public void CloseAndSyncMarker_RunTheirOperationsForThisExecution_OneExecutionForTheWholeRun()
    {
        using TestLayer t = Layer();

        RunSnapshot end = Run(TestScripts.Script(
            "- call: { action: diagnostics.audio.close, with: { context: first, timeout: 6 } }",
            "- call: { action: diagnostics.sync-marker, with: { name: screen-sync, timeout: 10 } }",
            "- end:"));

        end.State.Should().Be(StepState.Passed);
        Guid execution = _browser.Executions.Distinct().Should().ContainSingle().Subject;
        _browser.Calls.Should().Equal($"close {execution} first 6", $"sync-marker {execution} screen-sync 10", $"release {execution}");
    }

    [Fact]
    public void TheSameBuiltScript_RunTwice_UsesAFreshExecutionEachTime_EachReleasedOnce()
    {
        using TestLayer t = Layer();
        ScriptProgram program = ScriptEngine.Create().Load(TestScripts.Script(Tone, Tone.Replace("before", "after", StringComparison.Ordinal), "- end:"));

        _ = program.Run(_log.Changed, CancellationToken.None);
        _ = program.Run(_log.Changed, CancellationToken.None);

        Guid[] executions = [.. _browser.Executions.Distinct()];
        executions.Should().HaveCount(2);
        _browser.Calls.Should().Equal(
            $"tone {executions[0]}",
            $"tone {executions[0]}",
            $"release {executions[0]}",
            $"tone {executions[1]}",
            $"tone {executions[1]}",
            $"release {executions[1]}");
    }

    [Fact]
    public void ARunWithNoBrowserOperation_ReleasesNothing()
    {
        using TestLayer t = Layer();

        RunSnapshot end = Run(TestScripts.Script("- call: { action: application.stop }", "- end:"));

        end.State.Should().Be(StepState.Passed);
        _browser.Calls.Should().BeEmpty();
    }

    [Fact]
    public void AFailedOperation_FailsItsStepWithItsReason_AsksForTheShutdown_AndTheRunStillReleasesItsExecution()
    {
        using TestLayer t = Layer();
        _browser.Outcome = _ => Task.FromException(new InvalidOperationException("The page failed: Error: the audio context stayed suspended"));

        RunSnapshot end = Run(TestScripts.Script(Tone, "- call: { action: application.stop }", "- end:"));

        end.State.Should().Be(StepState.Failed);
        end.Steps[0].Reason.Should().Be("The page failed: Error: the audio context stayed suspended");
        _order.Should().Equal("end requested");
        _browser.Calls.Should().EndWith($"release {_browser.Executions[0]}");
    }

    [Fact]
    public void AnOperationPastItsTimeout_FailsItsStepNamingWhatTimedOut()
    {
        using TestLayer t = Layer();
        _browser.Outcome = _ => Task.FromException(new TimeoutException("The tone before did not finish within 5 seconds."));

        RunSnapshot end = Run(TestScripts.Script(Tone, "- end:"));

        end.State.Should().Be(StepState.Failed);
        end.Steps[0].Reason.Should().Be("The tone before did not finish within 5 seconds.");
        _browser.Calls.Should().EndWith($"release {_browser.Executions[0]}");
    }

    [Fact]
    public async Task StoppingTheRunDuringAnOperation_StopsTheStep_AndReleasesTheExecution()
    {
        using TestLayer t = Layer();
        using var stopping = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _browser.Outcome = token =>
        {
            started.SetResult();
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = token.Register(() => stopped.TrySetCanceled(token));
            return stopped.Task;
        };
        ScriptProgram program = ScriptEngine.Create().Load(TestScripts.Script(Tone, "- end:"));

        Task<RunSnapshot> run = Task.Run(() => program.Run(_log.Changed, stopping.Token), CancellationToken.None);
        await started.Task;
        await stopping.CancelAsync();
        RunSnapshot end = await run;

        end.State.Should().Be(StepState.Stopped);
        end.Steps[0].State.Should().Be(StepState.Stopped);
        _browser.Calls.Should().Equal($"tone {_browser.Executions[0]}", $"release {_browser.Executions[0]}");
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public void TheActionsReaders_RefuseWhatTheSpecificationRefuses_WhenTheScriptLoads(string call, string message)
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);

        Action load = () => ScriptEngine.Create().Load(TestScripts.Script(call, "- end:"));

        ScriptException refused = load.Should().Throw<ScriptException>().Which;
        refused.Message.Should().Be(message);
        refused.Gate.Should().Be(ScriptGate.Meaning);
    }

    [Theory]
    [MemberData(nameof(SequenceRefusals))]
    public void TheSequencesReader_RefusesWhatTheSpecificationRefuses_WithThePathAndLine(string[] context, string[] segments, string message)
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);

        Action load = () => ScriptEngine.Create().Load(SequenceScript(context, segments));

        ScriptException refused = load.Should().Throw<ScriptException>().Which;
        refused.Message.Should().Be(message);
        refused.Gate.Should().Be(ScriptGate.Meaning);
    }

    [Theory]
    [MemberData(nameof(Examples))]
    public void TheSpecificationsAudioAndMarkerExamples_LoadWithTheFixturesOwnWait_AndNotWithoutIt(string script, string task, int line)
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        ScriptEngine fixture = ScriptEngine.Create(TestActions.With(FixtureActions.Wait(new Dictionary<string, Task>(StringComparer.Ordinal) { [task] = Task.CompletedTask }, new FakeTimeProvider())));

        fixture.Load(script).Should().NotBeNull();
        Action production = () => ScriptEngine.Create().Load(script);
        production.Should().Throw<ScriptException>().WithMessage($"Line {line}: fixture.wait is not an action.");
    }

    // A ramp segment on one line, as the specification's examples give it.
    private static string Ramp(string name, string offset) => $"- {{ name: {name}, waveform: ramp, offset: {offset}, seconds: 0.4, level: 0.5, channel: left }}";

    // A sequence call whose open and keepOpen lines are lines 8 and 9, its segments line 10 and its first segment line 11.
    private static string SequenceScript(string[] context, string[] segments) => TestScripts.Script(
    [
        "- call:",
        "    action: diagnostics.audio.sequence",
        "    with:",
        "      name: measured",
        "      context: first",
        .. context.Select(line => "      " + line),
        segments.Length == 0 ? "      segments: []" : "      segments:",
        .. segments.Select(line => "      " + line),
        "      timeout: 6",
        "- end:",
    ]);

    // Runs a script to its end.
    private RunSnapshot Run(string script) => ScriptEngine.Create().Load(script).Run(_log.Changed, CancellationToken.None);

    // The layer a run's services come from: the display (drawing at once), the recording, a run control that writes when
    // it is asked to end, and the test's browser, over the engine's and the script language's own.
    private TestLayer Layer() =>
        TestLookup.Begin(Unfaked.Production)
            .Use(TestDiagnosticsDisplay.Showing(_log))
            .Use(TestRunRecorder.Create(_log))
            .Use<IRunControl>(new OrderedControl(_order))
            .Use(RecordingBrowser.Create(_browser));

    /// <summary>A run control that writes when it is asked to end.</summary>
    internal sealed class OrderedControl(List<string> order) : IRunControl
    {
        public bool EndRequested { get; private set; }

        public void RequestEnd()
        {
            EndRequested = true;
            order.Add("end requested");
        }
    }

    /// <summary>What the test's browser was asked, in order, and how its operations end (at once by default).</summary>
    internal sealed class BrowserCalls
    {
        internal List<string> Calls { get; } = [];

        internal List<Guid> Executions { get; } = [];

        internal List<ToneSpec> Tones { get; } = [];

        internal List<AudioSequence> Sequences { get; } = [];

        internal Func<CancellationToken, Task> Outcome { get; set; } = _ => Task.CompletedTask;

        internal Task Called(string call, Guid execution, CancellationToken stopping)
        {
            Calls.Add(call);
            Executions.Add(execution);
            return Outcome(stopping);
        }
    }

    /// <summary>
    /// The browser's Diagnostics as a test sees them: each operation and release written to the test's
    /// <see cref="BrowserCalls"/> with its execution and arguments.
    /// </summary>
    internal sealed class RecordingBrowser : IBrowserDiagnostics
    {
        private readonly BrowserCalls _calls;

        private RecordingBrowser(BrowserCalls calls) => _calls = calls;

        public Task ToneAsync(Guid execution, ToneSpec tone, CancellationToken stopping)
        {
            _calls.Tones.Add(tone);
            return _calls.Called($"tone {execution}", execution, stopping);
        }

        public Task SequenceAsync(Guid execution, AudioSequence sequence, CancellationToken stopping)
        {
            _calls.Sequences.Add(sequence);
            return _calls.Called($"sequence {execution}", execution, stopping);
        }

        public Task CloseAudioAsync(Guid execution, string context, TimeSpan timeout, CancellationToken stopping) =>
            _calls.Called($"close {execution} {context} {timeout.TotalSeconds}", execution, stopping);

        public Task SyncMarkerAsync(Guid execution, string name, TimeSpan timeout, CancellationToken stopping) =>
            _calls.Called($"sync-marker {execution} {name} {timeout.TotalSeconds}", execution, stopping);

        public Task<PageReadiness> WhenPageReadyAsync(long pageRevision, CancellationToken stopping) =>
            throw new NotSupportedException("These tests ask the browser for sound and markers only.");

        public Task ReleaseAsync(Guid execution)
        {
            _calls.Calls.Add($"release {execution}");
            return Task.CompletedTask;
        }

        internal static IBrowserDiagnostics Create(BrowserCalls calls) => new RecordingBrowser(calls);
    }
}
