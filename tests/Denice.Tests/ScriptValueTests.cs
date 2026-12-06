// Copyright (c) Denice.ai. All rights reserved.

using Denice.Scripting.Values;
using FluentAssertions;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// A script's values: what is the same (the same kind and contents), how a value is written and described in a
/// reason, and a fact's reading.
/// </summary>
public sealed class ScriptValueTests
{
    private static readonly ScriptValue Gpu = Record(("name", ScriptValue.Text("M2")), ("cores", ScriptValue.Number(10)));

    public static TheoryData<ScriptValue, ScriptValue, bool> Pairs() => new()
    {
        { ScriptValue.Text("a"), ScriptValue.Text("a"), true },
        { ScriptValue.Text("a"), ScriptValue.Text("A"), false },
        { ScriptValue.Number(1), ScriptValue.Number(1.0m), true },
        { ScriptValue.Number(1), ScriptValue.Text("1"), false },
        { ScriptValue.Truth(true), ScriptValue.Truth(true), true },
        { ScriptValue.Truth(true), ScriptValue.Truth(false), false },
        { ScriptValue.List([ScriptValue.Number(1)]), ScriptValue.List([ScriptValue.Number(1)]), true },
        { ScriptValue.List([ScriptValue.Number(1)]), ScriptValue.List([ScriptValue.Number(2)]), false },
        { ScriptValue.List([ScriptValue.Number(1)]), ScriptValue.List([]), false },
        { Gpu, Record(("cores", ScriptValue.Number(10)), ("name", ScriptValue.Text("M2"))), true },
        { Gpu, Record(("name", ScriptValue.Text("M2"))), false },
        { Gpu, Record(("name", ScriptValue.Text("M2")), ("threads", ScriptValue.Number(10))), false },
    };

    [Theory]
    [MemberData(nameof(Pairs))]
    public void Same_IsTheSameKindWithTheSameContents(ScriptValue first, ScriptValue second, bool same)
    {
        ScriptValue.Same(first, second).Should().Be(same);
        ScriptValue.Same(second, first).Should().Be(same);
    }

    [Fact]
    public void AValue_IsWrittenAsAScriptWouldWriteIt_AndDescribedForAReason()
    {
        ScriptValue list = ScriptValue.List([ScriptValue.Number(2.5m), ScriptValue.Text("a"), ScriptValue.Truth(false)]);

        list.ToString().Should().Be("[ 2.5, a, false ]");
        Gpu.ToString().Should().Be("{ cores: 10, name: M2 }");
        list.Describe().Should().Be("a list");
        Gpu.Describe().Should().Be("a record");
        ScriptValue.Text("macos").Describe().Should().Be("“macos”");
        ScriptValue.Number(-3).Describe().Should().Be("-3");
        ScriptValue.Truth(true).Describe().Should().Be("true");
        list.Kind.Should().Be(ScriptValueKind.List);
    }

    [Fact]
    public void Order_IsForTwoNumbersOrTwoTexts()
    {
        ScriptValue.Less(ScriptValue.Number(1), ScriptValue.Number(2)).Should().BeTrue();
        ScriptValue.Greater(ScriptValue.Text("b"), ScriptValue.Text("a")).Should().BeTrue();
        FluentActions.Invoking(() => ScriptValue.Less(ScriptValue.Truth(true), ScriptValue.Number(1)))
            .Should().Throw<ScriptStepException>().WithMessage("less compares two numbers or two texts, not true and 1.");
    }

    [Fact]
    public void AFactReading_IsAValue_OrUnknownWithItsReason()
    {
        FactReading known = FactReading.Known(ScriptValue.Number(8));
        FactReading unknown = FactReading.Unknown("No DMI table.");

        FactReading.ValueOf(known, "cores").Should().BeSameAs(known.Value);
        known.Reason.Should().BeNull();
        unknown.Value.Should().BeNull();
        FluentActions.Invoking(() => FactReading.ValueOf(unknown, "maker"))
            .Should().Throw<ScriptStepException>().WithMessage("The fact maker is Unknown: No DMI table.");
    }

    [Fact]
    public void ScriptStepException_HasTheStandardConstructors()
    {
        var inner = new InvalidOperationException("inner");

        new ScriptStepException().Message.Should().NotBeEmpty();
        new ScriptStepException("reason").Message.Should().Be("reason");
        new ScriptStepException("reason", inner).InnerException.Should().BeSameAs(inner);
    }

    private static ScriptValue Record(params (string Name, ScriptValue Value)[] members) =>
        ScriptValue.Record(members.Select(member => KeyValuePair.Create(member.Name, member.Value)));
}
