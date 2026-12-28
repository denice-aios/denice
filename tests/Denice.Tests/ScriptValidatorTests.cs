// Copyright (c) Denice.ai. All rights reserved.

using Denice.Scripting;
using Denice.Scripting.Values;
using Denice.TestHelpers;
using Denice.Yaml;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// The four gates a diagnostics script passes before it is built: 1 Reading, 2 Shape, 3 Meaning, 4 Rules. A script that
/// fails one never starts, and the error names the line. The first four cases are the page's own broken scripts, with
/// the page's own messages.
/// </summary>
public sealed class ScriptValidatorTests
{
    private readonly ScriptEngine _engine = ScriptEngine.Create();

    public static TheoryData<string, ScriptGate, string> ThePagesBrokenScripts() => new()
    {
        {
            TestScripts.Script("- call:", "    action: diagnostics.show", "    with: { card: os }", "    with: { card: cpu }", "- end:"),
            ScriptGate.Reading,
            "Line 6: with is already on line 5. A key appears once."
        },
        { TestScripts.Script("- if:", "    then:", "      - end:", "- end:"), ScriptGate.Shape, "Line 3: if needs test." },
        {
            TestScripts.Script("- call:", "    action: diagnostics.show", "    with: { card: gpu }", "- end:"),
            ScriptGate.Meaning,
            "Line 5: parameter card: is os, cpu or message, not gpu."
        },
        { TestScripts.Script("- call:", "    action: diagnostics.show", "    with: { card: cpu }"), ScriptGate.Rules, "Line 5: run must end with end." },
    };

    public static TheoryData<string, string> ShapeRefusals() => new()
    {
        { TestScripts.Lines("language: denice-script/2", "run:", "  - end:"), "Line 1: language is denice-script/1, not denice-script/2." },
        { TestScripts.Lines("language: [ denice-script/1 ]", "run:", "  - end:"), "Line 1: language is denice-script/1, not a list." },
        { "- end:", "Line 1: A script is a mapping that starts with language: denice-script/1." },
        { TestScripts.Language, "Line 1: A script needs run." },
        { TestScripts.Lines(TestScripts.Language, "run:", "  - end:", "name: x"), "Line 4: A script takes language, run, settings and features, not name." },
        { TestScripts.Lines(TestScripts.Language, "features: 410", "run:", "  - end:"), "Line 2: features lists the issue numbers of the Features the script demonstrates, like features: [ 410 ]." },
        { TestScripts.Lines(TestScripts.Language, "features: [ tabs ]", "run:", "  - end:"), "Line 2: features lists the issue numbers of the Features the script demonstrates, like features: [ 410 ]." },
        { TestScripts.Lines(TestScripts.Language, "features: [ 0 ]", "run:", "  - end:"), "Line 2: features lists the issue numbers of the Features the script demonstrates, like features: [ 410 ]." },
        { TestScripts.Lines(TestScripts.Language, "run: 5"), "Line 2: run is a list of steps, each on its own '- ' line." },
        { TestScripts.Script("- jump:"), "Line 3: jump is not a command. A command is call, end, if, switch, for-each or while." },
        { TestScripts.Script("- end"), "Line 3: A step is one command on its own '- ' line: call, end, if, switch, for-each or while." },
        { TestScripts.Script("- end:", "  if: 1"), "Line 3: A step is one command on its own '- ' line: call, end, if, switch, for-each or while." },
        { TestScripts.Script("- end: now"), "Line 3: end takes nothing." },
        { TestScripts.Script("- call: { with: { card: os } }"), "Line 3: call needs action." },
        { TestScripts.Script("- call: { action: diagnostics.show, using: x }"), "Line 3: call takes action and with, not using." },
        { TestScripts.Script("- call: { action: 'diagnostics.show' }"), "Line 3: action names an action, like action: diagnostics.show." },
        { TestScripts.Script("- call: { action: diagnostics.show, with: os }"), "Line 3: with holds name: value pairs, like with: { card: os }." },
        { TestScripts.Script("- call: { action: diagnostics.show, with: { card: } }"), "Line 3: card needs a value." },
        { TestScripts.Script("- call:", "    action: diagnostics.wait", "    with:", "      since: start", "      seconds:"), "Line 7: seconds needs a value." },
        { TestScripts.Script("- if: 5"), "Line 3: if takes test, then and else." },
        { TestScripts.Script("- if: { test: true, then: [] }"), "Line 3: then is a list of steps, each on its own '- ' line." },
        { TestScripts.Script("- if:", "    test:", "    then:", "      - end:"), "Line 4: test needs a value." },
        {
            TestScripts.Script("- if: { test: { maybe: x }, then: [ { end: } ] }"),
            "Line 3: A value is a literal, or one of fact, var, equal, less, greater, and, or or not, like { fact: os.type }."
        },
        { TestScripts.Script("- if: { test: [ true ], then: [ { end: } ] }"), "Line 3: A value is a literal, or one of fact, var, equal, less, greater, and, or or not, like { fact: os.type }." },
        { TestScripts.Script("- if: { test: null, then: [ { end: } ] }"), "Line 3: A script has no empty value; write \"null\" in quotes to mean the text." },
        { TestScripts.Script("- if: { test: { fact: 'os' }, then: [ { end: } ] }"), "Line 3: fact names a fact, like { fact: os.type }." },
        { TestScripts.Script("- if: { test: { var: 9x }, then: [ { end: } ] }"), "Line 3: var names a variable, like { var: gpu } or { var: gpu.software }." },
        { TestScripts.Script("- if: { test: { equal: [ a ] }, then: [ { end: } ] }"), "Line 3: equal compares two values, like { equal: [ a, b ] }." },
        { TestScripts.Script("- if: { test: { less: a }, then: [ { end: } ] }"), "Line 3: less compares two values, like { less: [ a, b ] }." },
        { TestScripts.Script("- if: { test: { and: [ true ] }, then: [ { end: } ] }"), "Line 3: and needs two or more values, like { and: [ a, b ] }." },
        { TestScripts.Script("- if: { test: { not: }, then: [ { end: } ] }"), "Line 3: not needs a value." },
        { TestScripts.Script("- switch: { on: x, cases: x }"), "Line 3: cases is a list of cases, each - match: [ … ] with do: [ … ]." },
        { TestScripts.Script("- switch: { on: x, cases: [ { match: [ a ] } ] }"), "Line 3: A case needs do." },
        { TestScripts.Script("- switch: { on: x, cases: [ { match: a, do: [ { end: } ] } ] }"), "Line 3: match is a list of literals, like match: [ macos ]." },
        { TestScripts.Script("- switch: { on: x, cases: [ { match: [ { fact: a } ], do: [ { end: } ] } ] }"), "Line 3: match is a list of literals, like match: [ macos ]." },
        { TestScripts.Script("- for-each: { in: { fact: gpus }, as: 'a b', do: [ { end: } ] }"), "Line 3: as names the item, like as: gpu." },
        { TestScripts.Script("- while: { test: true }"), "Line 3: while needs do." },
    };

    public static TheoryData<string, string> MeaningRefusals() => new()
    {
        { TestScripts.Script("- call: { action: diagnostics.hide, with: { card: os } }", "- end:"), "Line 3: diagnostics.hide is not an action." },
        { TestScripts.Script("- call: { action: diagnostics.show, with: { card: os, size: big } }", "- end:"), "Line 3: diagnostics.show takes parameters card: and message:, not size:." },
        { TestScripts.Script("- call: { action: diagnostics.show }", "- end:"), "Line 3: diagnostics.show needs parameter card:." },
        { TestScripts.Script("- call: { action: diagnostics.show, with: { card: 4 } }", "- end:"), "Line 3: parameter card: is os, cpu or message, not 4." },
        { TestScripts.Script("- call: { action: diagnostics.show, with: { card: [ os ] } }", "- end:"), "Line 3: parameter card: is os, cpu or message, not a list." },
        { TestScripts.Script("- if: { test: { fact: os.typo }, then: [ { end: } ] }", "- end:"), "Line 3: os.typo is not a fact." },
        { TestScripts.Script("- if: { test: { var: gpu }, then: [ { end: } ] }", "- end:"), "Line 3: gpu is not a variable here; only for-each makes one." },
        { TestScripts.Script("- if: { test: yes, then: [ { end: } ] }", "- end:"), "Line 3: test must be true or false, not yes." },
        { TestScripts.Script("- while: { test: 1, do: [ { end: } ] }", "- end:"), "Line 3: test must be true or false, not 1." },
        { TestScripts.Script("- if: { test: { and: [ true, 4 ] }, then: [ { end: } ] }", "- end:"), "Line 3: and must be true or false, not 4." },
        { TestScripts.Script("- if: { test: { not: text }, then: [ { end: } ] }", "- end:"), "Line 3: not must be true or false, not text." },
        { TestScripts.Script("- if: { test: { less: [ true, 4 ] }, then: [ { end: } ] }", "- end:"), "Line 3: less compares numbers or texts, not true." },
        { TestScripts.Script("- if: { test: { greater: [ 4, false ] }, then: [ { end: } ] }", "- end:"), "Line 3: greater compares numbers or texts, not false." },
        { TestScripts.Script("- switch: { on: { fact: nope }, cases: [ { match: [ a ], do: [ { end: } ] } ] }", "- end:"), "Line 3: nope is not a fact." },
        { TestScripts.Script("- for-each: { in: 5, as: gpu, do: [ { end: } ] }", "- end:"), "Line 3: in needs a list, like in: { fact: gpus }." },
        { TestScripts.Script("- for-each: { in: { equal: [ 1, 1 ] }, as: gpu, do: [ { end: } ] }", "- end:"), "Line 3: in needs a list, like in: { fact: gpus }." },
        {
            TestScripts.Script(
                "- for-each:",
                "    in: { fact: gpus }",
                "    as: gpu",
                "    do:",
                "      - for-each: { in: { fact: gpus }, as: gpu, do: [ { end: } ] }",
                "- end:"),
            "Line 7: gpu is already a variable here; name the item something else."
        },
        {
            TestScripts.Script(
                "- for-each: { in: { fact: gpus }, as: gpu, do: [ { call: { action: diagnostics.show, with: { card: os } } } ] }",
                "- if: { test: { var: gpu.software }, then: [ { end: } ] }",
                "- end:"),
            "Line 4: gpu is not a variable here; only for-each makes one."
        },
    };

    public static TheoryData<string, string> RulesRefusals() => new()
    {
        { TestScripts.Script("- end:", "- end:"), "Line 4: Nothing can follow end in its list; this step would never run." },
        {
            TestScripts.Script("- if:", "    test: true", "    then:", "      - end:", "      - call: { action: diagnostics.show, with: { card: os } }", "- end:"),
            "Line 7: Nothing can follow end in its list; this step would never run."
        },
        { TestScripts.Script("- if: { test: true, then: [ { end: } ] }"), "Line 3: run must end with end." },
        {
            TestScripts.Script("- call: { action: application.stop }", "- call: { action: pause, with: { seconds: 1 } }", "- end:"),
            "Line 3: application.stop comes right before run's end, with nothing between them."
        },
        {
            TestScripts.Script("- call: { action: application.stop }", "- call: { action: application.stop }", "- end:"),
            "Line 3: application.stop comes right before run's end, with nothing between them."
        },
        {
            TestScripts.Script("- if: { test: true, then: [ { call: { action: application.stop } }, { end: } ] }", "- end:"),
            "Line 3: application.stop is a step of run itself, right before its end, not inside another step."
        },
        {
            TestScripts.Script("- while:", "    test: false", "    do:", "      - call: { action: application.stop }", "- call: { action: application.stop }", "- end:"),
            "Line 6: application.stop is a step of run itself, right before its end, not inside another step."
        },
    };

    [Theory]
    [MemberData(nameof(ThePagesBrokenScripts))]
    public void Load_ThePagesBrokenScripts_FailTheirGate_WithThePagesMessage(string script, ScriptGate gate, string message)
    {
        using TestLayer t = Layer();
        ScriptException error = Refusal(script);

        error.Gate.Should().Be(gate);
        error.Message.Should().Be(message);
    }

    [Fact]
    public void Load_YourScript_PassesAllFourGates()
    {
        using TestLayer t = Layer();
        _engine.Load(TestScripts.YourScript).Should().NotBeNull();
    }

    [Fact]
    public void Load_AScriptNamingTheFeaturesItDemonstrates_PassesAllFourGates()
    {
        using TestLayer t = Layer();
        _engine.Load(TestScripts.Lines(TestScripts.Language, "features: [ 410, 431 ]", "run:", "  - end:")).Should().NotBeNull();
    }

    [Fact]
    public void Load_TheSwitchAndLoopShapes_PassAllFourGates()
    {
        using TestLayer t = Layer();
        string script = TestScripts.Script(
            "- switch:",
            "    on: { fact: os.type }",
            "    cases:",
            "      - match: [ macos ]",
            "        do: [ { call: { action: diagnostics.show, with: { card: os } } } ]",
            "    default:",
            "      - end:",
            "- for-each:",
            "    in: { fact: gpus }",
            "    as: gpu",
            "    do:",
            "      - if:",
            "          test: { and: [ { equal: [ { var: gpu.software }, true ] }, { not: { less: [ { fact: cores }, 4 ] } } ] }",
            "          then: [ { call: { action: diagnostics.show, with: { card: cpu } } } ]",
            "          else: [ { while: { test: { or: [ false, false ] }, do: [ { end: } ] } } ]",
            "- end:");

        _engine.Load(script).Should().NotBeNull();
    }

    [Theory]
    [MemberData(nameof(ShapeRefusals))]
    public void Load_RefusesAtShape_NamingTheLine(string script, string message)
    {
        using TestLayer t = Layer();
        ScriptException error = Refusal(script);

        error.Gate.Should().Be(ScriptGate.Shape);
        error.Message.Should().Be(message);
    }

    [Theory]
    [MemberData(nameof(MeaningRefusals))]
    public void Load_RefusesAtMeaning_NamingTheLine(string script, string message)
    {
        using TestLayer t = Layer();
        ScriptException error = Refusal(script);

        error.Gate.Should().Be(ScriptGate.Meaning);
        error.Message.Should().Be(message);
    }

    [Fact]
    public void Load_AQuotedWord_IsTheParametersWordJustTheSame()
    {
        using TestLayer t = Layer();
        _engine.Load(TestScripts.Script("- call: { action: diagnostics.show, with: { card: 'os' } }", "- end:")).Should().NotBeNull();
    }

    [Theory]
    [MemberData(nameof(RulesRefusals))]
    public void Load_RefusesAtRules_NamingTheLine(string script, string message)
    {
        using TestLayer t = Layer();
        ScriptException error = Refusal(script);

        error.Gate.Should().Be(ScriptGate.Rules);
        error.Message.Should().Be(message);
    }

    [Fact]
    public void Load_TextThatIsNotStrictYaml_FailsAtReading_WithTheReadersErrorInside()
    {
        using TestLayer t = Layer();
        ScriptException error = Refusal(TestScripts.Script("- end: &anchor"));

        error.Gate.Should().Be(ScriptGate.Reading);
        error.Line.Should().Be(3);
        error.InnerException.Should().BeOfType<YamlException>();
    }

    [Fact]
    public void ScriptException_KeepsTheLine_AndHasTheStandardConstructors()
    {
        using TestLayer t = Layer();
        var inner = new InvalidOperationException("inner");

        Refusal(TestScripts.Script("- jump:")).Line.Should().Be(3);
        new ScriptException().Line.Should().Be(0);
        new ScriptException("plain").Message.Should().Be("plain");
        new ScriptException("wrapped", inner).InnerException.Should().BeSameAs(inner);
    }

    // The layer a load's services come from: the display, the test's facts and the clock; nothing else.
    private static TestLayer Layer() =>
        TestLookup.Begin(Unfaked.Fail)
            .Use(TestDiagnosticsDisplay.Showing(new ScriptRunLog()))
            .Use<IScriptFacts>(new TestScriptFacts())
            .Use<TimeProvider>(new FakeTimeProvider());

    private ScriptException Refusal(string script)
    {
        Action load = () => _engine.Load(script);
        return load.Should().Throw<ScriptException>().Which;
    }
}
