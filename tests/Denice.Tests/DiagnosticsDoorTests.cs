// Copyright (c) Denice.ai. All rights reserved.

using System.Threading.Channels;
using Denice.Abstractions.Contracts;
using Denice.Scripting;
using Denice.Scripting.Run;
using Denice.Scripting.Values;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// Opening and closing Diagnostics from a script (Tim: a run starts with Diagnostics closed): <c>diagnostics.open</c> and
/// <c>diagnostics.close</c> take no parameters and pass once the screen has done it; an open that does not finish within
/// ten seconds fails its step with the reason; and a run that never opens Diagnostics never asks the screen to, and passes.
/// </summary>
public sealed class DiagnosticsDoorTests : IDisposable
{
    private readonly ScriptRunLog _log = new();
    private readonly FakeTimeProvider _time = new();
    private readonly Channel<TimeSpan> _timers = Channel.CreateUnbounded<TimeSpan>();
    private TestLayer? _registered;

    /// <inheritdoc />
    public void Dispose() => _registered?.Dispose();

    [Fact]
    public async Task OpenAndClose_AskTheScreen_AndPassOnceItHasDoneIt()
    {
        using TestLayer t = Layer(TestDiagnosticsDisplay.Opening(_log, (_, _) => Task.CompletedTask));

        RunSnapshot end = await RunAsync(TestScripts.Script(
            "- call: { action: diagnostics.open }",
            "- call: { action: diagnostics.close }",
            "- end:"));

        end.State.Should().Be(StepState.Passed);
        _log.Doors.Should().Equal("open", "close");
        end.Steps.Select(step => step.Stage).Should().Equal("Diagnostics is open", "Diagnostics is closed", "The recording stopped");
        _log.Snapshots.SelectMany(snapshot => snapshot.Steps).Select(step => step.Stage).Distinct(StringComparer.Ordinal)
            .Should().Contain(["Opening Diagnostics", "Closing Diagnostics"]);
    }

    [Fact]
    public async Task AnOpenThatDoesNotFinishWithinTenSeconds_FailsItsStep_WithTheReason()
    {
        var never = new TaskCompletionSource();
        using TestLayer t = Layer(TestDiagnosticsDisplay.Opening(_log, (_, _) => never.Task));

        RunSnapshot end = await RunAsync(TestScripts.Script("- call: { action: diagnostics.open }", "- end:"));

        end.Steps[0].State.Should().Be(StepState.Failed);
        end.Steps[0].Reason.Should().Be("Diagnostics did not open within 10 seconds.");
    }

    [Fact]
    public async Task ARunThatNeverOpensDiagnostics_NeverAsksTheScreenToOpenIt_AndPasses()
    {
        using TestLayer t = Layer(TestDiagnosticsDisplay.Opening(_log, (_, _) => throw new InvalidOperationException("Diagnostics was opened.")));

        RunSnapshot end = await RunAsync(TestScripts.Script("- call: { action: pause, with: { seconds: 1 } }", "- end:"));

        end.State.Should().Be(StepState.Passed);
        _log.Doors.Should().BeEmpty();
    }

    [Theory]
    [InlineData("diagnostics.open")]
    [InlineData("diagnostics.close")]
    public void OpenAndClose_TakeNoParameters(string action)
    {
        using TestLayer t = Layer(TestDiagnosticsDisplay.Showing(_log));
        Action load = () => ScriptEngine.Create().Load(TestScripts.Script($"- call: {{ action: {action}, with: {{ card: os }} }}", "- end:"));

        load.Should().Throw<ScriptException>().Which.Message.Should().Be($"Line 3: {action} takes no parameters, not card:.");
    }

    // The layer a run's services come from: the script language's own (beneath), then the display, the observed clock
    // and the recording.
    private TestLayer Layer(IDiagnosticsDisplay display)
    {
        _registered = TestLookup.Begin(Unfaked.Fail).Register(Engine.Registration.Register).Register(Scripting.Registration.Register);
        return TestLookup.Begin(Unfaked.Production)
            .Use(display)
            .Use<TimeProvider>(ObservedClock.Create(_time, _timers.Writer))
            .Use(TestRunRecorder.Create(_log));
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
