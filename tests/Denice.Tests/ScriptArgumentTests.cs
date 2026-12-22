// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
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
/// A call's arguments as literal data (Diagnostics run control, "Read structured arguments as literals"): scalars, lists
/// and records are read recursively, and an action's own typed reader refuses, when the script loads, a field it does not
/// take, a field it needs and is not given, a repeated name, a value of the wrong kind and a field that does not apply,
/// each with its YAML path and line; the duration parameters refuse a missing, zero, negative, quoted or out-of-range
/// time; and the examples of the specification whose actions exist load through the engine. The list-of-records reader
/// here is the test's own action, built the way an action's reader is built.
/// </summary>
public sealed class ScriptArgumentTests : IDisposable
{
    private const string Smoke = """
        language: denice-script/1
        run:
        - call:
            action: pause
            with:
              seconds: 2.5
        - call:
            action: application.stop
        - end:
        """;

    private const string DiagnosticsSlice = """
        language: denice-script/1
        run:
        - call:
            action: diagnostics.open
        - call:
            action: diagnostics.show
            with:
              card: os
        - call:
            action: diagnostics.show
            with:
              card: cpu
        - call:
            action: pause
            with:
              seconds: 20
        - call:
            action: fixture.wait
            with:
              name: card-observations
              timeout: 30
        - call:
            action: application.stop
        - end:
        """;

    private static readonly ActionParameter Segments = ActionParameter.Read("segments", ReadSegments);

    private readonly TestLayer _registered = TestLookup.Begin(Unfaked.Fail).Register(Denice.Engine.Registration.Register).Register(Scripting.Registration.Register);
    private readonly List<string> _read = [];

    public static TheoryData<string[], string> Refusals() => new()
    {
        { ["      - { name: lead, waveform: ramp, level: 0.5 }", "      - { name: tail, waveform: ramp, level: 0.5, colour: red }"], "Line 8: parameter segments[1]: takes name:, waveform:, level: and frequencyHz:, not colour:." },
        { ["      - name: lead", "        waveform: ramp"], "Line 7: parameter segments[0]: needs level:." },
        { ["      - { name: lead, waveform: ramp, level: 0.5 }", "      - { name: tail, waveform: ramp, level: 0.5 }", "      - { name: lead, waveform: sine, level: 0.5, frequencyHz: 440 }"], "Line 9: parameter segments[2].name: repeats lead, the name of segments[0]." },
        { ["      - name: lead", "        waveform: ramp", "        level: \"0.5\""], "Line 9: parameter segments[0].level: is a number greater than 0 and at most 1, not 0.5." },
        { ["      - { name: lead, waveform: ramp, level: 2 }"], "Line 7: parameter segments[0].level: is a number greater than 0 and at most 1, not 2." },
        { ["      - { name: lead, waveform: ramp, level: 0.5, frequencyHz: 440 }"], "Line 7: parameter segments[0].frequencyHz: is only for waveform: sine." },
        { ["      - { name: lead, waveform: sine, level: 0.5 }"], "Line 7: parameter segments[0]: needs frequencyHz: with waveform: sine." },
        { ["      - { name: lead, waveform: square, level: 0.5 }"], "Line 7: parameter segments[0].waveform: is ramp or sine, not square." },
        { ["      - lead"], "Line 7: parameter segments[0]: is a record, not lead." },
    };

    public static TheoryData<string, string> DurationRefusals() => new()
    {
        { "timeout: 0", "Line 3: parameter timeout: is a number greater than 0, not 0." },
        { "timeout: -5", "Line 3: parameter timeout: is a number greater than 0, not -5." },
        { "timeout: \"5\"", "Line 3: parameter timeout: is a number greater than 0, not 5." },
        { "timeout: true", "Line 3: parameter timeout: is a number greater than 0, not true." },
        { "timeout: [ 5 ]", "Line 3: parameter timeout: is a number greater than 0, not a list." },
        { "timeout: 0.00000001", "Line 3: parameter timeout: is a number greater than 0, not 0.00000001." },
        { "timeout: 99999999999999999999", "Line 3: parameter timeout: is at most 922337203685 seconds, not 99999999999999999999." },
    };

    /// <inheritdoc />
    public void Dispose() => _registered.Dispose();

    [Fact]
    public void ListsAndRecords_AreReadAsData_AllTheWayDown()
    {
        var log = new ScriptRunLog();
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use(TestDiagnosticsDisplay.Showing(log)).Use(TestRunRecorder.Create(log));
        ScriptProgram program = SegmentsEngine().Load(Script(
            "      - name: lead",
            "        waveform: ramp",
            "        level: 0.5",
            "      - { name: tone, waveform: sine, level: 0.25, frequencyHz: 440 }"));

        RunSnapshot end = program.Run(log.Changed, CancellationToken.None);

        end.State.Should().Be(StepState.Passed);
        _read.Should().Equal("lead ramp 0.5", "tone sine 0.25 440");
        end.Steps[0].Command.Should().Be("test.segments segments: [ { level: 0.5, name: lead, waveform: ramp }, { frequencyHz: 440, level: 0.25, name: tone, waveform: sine } ]");
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public void AnActionsReader_RefusesWhatItDoesNotAccept_WithThePathAndLine(string[] segments, string message)
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);

        Action load = () => SegmentsEngine().Load(Script(segments));

        ScriptException refused = load.Should().Throw<ScriptException>().Which;
        refused.Message.Should().Be(message);
        refused.Gate.Should().Be(ScriptGate.Meaning);
    }

    [Fact]
    public void AnEmptyValueInsideAList_IsRefusedAtShape_WithItsPath()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);

        Action load = () => SegmentsEngine().Load(Script("      - name:", "        waveform: ramp", "        level: 0.5"));

        ScriptException refused = load.Should().Throw<ScriptException>().Which;
        refused.Message.Should().Be("Line 7: segments[0].name needs a value.");
        refused.Gate.Should().Be(ScriptGate.Shape);
    }

    [Theory]
    [MemberData(nameof(DurationRefusals))]
    public void ADuration_IsAPositiveNumberOfSecondsThatFitsATimeSpan(string timeout, string message)
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        ScriptEngine engine = ScriptEngine.Create(TestActions.With(FixtureActions.Wait(new Dictionary<string, Task>(StringComparer.Ordinal) { ["boot-audio-ended"] = Task.CompletedTask }, new FakeTimeProvider())));

        Action load = () => engine.Load(TestScripts.Script($"- call: {{ action: fixture.wait, with: {{ name: boot-audio-ended, {timeout} }} }}", "- end:"));

        load.Should().Throw<ScriptException>().WithMessage(message);
    }

    [Theory]
    [InlineData("- call: { action: diagnostics.wait, with: { since: start } }", "Line 3: diagnostics.wait needs parameter seconds:.")]
    [InlineData("- call: { action: diagnostics.wait, with: { since: start, seconds: 2, until: 4 } }", "Line 3: diagnostics.wait takes parameters since: and seconds:, not until:.")]
    [InlineData("- call: { action: diagnostics.mark, with: { name: \"\" } }", "Line 3: parameter name: is empty.")]
    [InlineData("- call: { action: diagnostics.mark, with: { name: 4 } }", "Line 3: parameter name: must be a plain name of letters, digits, - and .; 4 is a number.")]
    [InlineData("- call: { action: diagnostics.mark, with: { name: true } }", "Line 3: parameter name: must be a plain name of letters, digits, - and .; true is true or false.")]
    [InlineData("- call: { action: diagnostics.mark, with: { name: [ a ] } }", "Line 3: parameter name: must be a plain name of letters, digits, - and .; it is a list.")]
    [InlineData("- call: { action: diagnostics.mark }", "Line 3: diagnostics.mark needs parameter name:.")]
    [InlineData("- call: { action: application.stop, with: { now: true } }", "Line 3: application.stop takes no parameters, not now:.")]
    public void TheRunControlActions_RefuseArgumentsTheyDoNotTake(string call, string message)
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);

        Action load = () => ScriptEngine.Create().Load(TestScripts.Script(call, "- end:"));

        load.Should().Throw<ScriptException>().WithMessage(message);
    }

    [Theory]
    [InlineData(Smoke)]
    public void TheSpecificationsExamples_LoadThroughTheEngine(string script)
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);

        ScriptEngine.Create().Load(script).Should().NotBeNull();
    }

    // The specification's OS-and-chip example is the shipped diagnostics/show-os-and-chip.yaml; the CI probe's
    // show-os.yaml is that example without the CPU card.
    [Theory]
    [InlineData("show-os-and-chip.yaml")]
    [InlineData("show-os.yaml")]
    public void TheShippedRecordingScripts_LoadThroughTheEngine(string name)
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);

        ScriptEngine.Create().Load(TestScripts.Shipped(name)).Should().NotBeNull();
    }

    [Fact]
    public void TheDiagnosticsSliceExample_LoadsWithTheFixturesOwnWait_AndNotWithoutIt()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        ScriptEngine fixture = ScriptEngine.Create(TestActions.With(FixtureActions.Wait(new Dictionary<string, Task>(StringComparer.Ordinal) { ["card-observations"] = Task.CompletedTask }, new FakeTimeProvider())));

        fixture.Load(DiagnosticsSlice).Should().NotBeNull();
        Action production = () => ScriptEngine.Create().Load(DiagnosticsSlice);
        production.Should().Throw<ScriptException>().WithMessage("Line 18: fixture.wait is not an action.");
    }

    // A test action's reader of a list of records, each a segment: name, waveform (ramp or sine), level in (0, 1], and
    // frequencyHz only for sine; the names are all different.
    private static IReadOnlyList<string> ReadSegments(ArgumentLiteral segments)
    {
        IReadOnlyList<ArgumentLiteral> items = segments.Items();
        var read = new List<string>(items.Count);
        var names = new List<ArgumentLiteral>(items.Count);
        foreach (ArgumentLiteral item in items)
        {
            ArgumentFields fields = item.Fields(["name", "waveform", "level"], ["frequencyHz"]);
            ArgumentLiteral name = fields.Required("name");
            names.Add(name);
            ArgumentLiteral waveform = fields.Required("waveform");
            if (waveform.Value.ToString() is not ("ramp" or "sine") || waveform.Value.Kind != ScriptValueKind.Text)
            {
                throw waveform.Refused("ramp or sine");
            }

            ArgumentLiteral level = fields.Required("level");
            decimal amount = level.Value.Kind == ScriptValueKind.Number ? decimal.Parse(level.Value.ToString(), CultureInfo.InvariantCulture) : 0;
            if (amount is <= 0 or > 1)
            {
                throw level.Refused("a number greater than 0 and at most 1");
            }

            ArgumentLiteral? frequency = fields.Optional("frequencyHz");
            bool sine = string.Equals(waveform.Value.ToString(), "sine", StringComparison.Ordinal);
            if (sine && frequency is null)
            {
                throw item.Refusal("needs frequencyHz: with waveform: sine");
            }

            if (!sine && frequency is not null)
            {
                throw frequency.Refusal("is only for waveform: sine");
            }

            read.Add(string.Join(' ', new[] { name.Value.ToString(), waveform.Value.ToString(), level.Value.ToString(), frequency?.Value.ToString() }.OfType<string>()));
        }

        ArgumentLiteral.Distinct(names);
        return read;
    }

    // A script whose one call gives the segments, the first on line 7.
    private static string Script(params string[] segments) =>
        TestScripts.Script(["- call:", "    action: test.segments", "    with:", "      segments:", .. segments, "- end:"]);

    // The engine over the production list and the test's segments action, which keeps what it read.
    private ScriptEngine SegmentsEngine() => ScriptEngine.Create(TestActions.With(ScriptAction.Of<IReadOnlyList<string>>(
        "test.segments",
        Segments,
        (segments, _) => _read.AddRange(segments),
        _ => new StepWords("Reading", "Read"))));
}
