// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Denice.Scripting.Script;
using Denice.Scripting.Values;

namespace Denice.Scripting.Actions;

/// <summary>
/// One parameter of an action: its name, the values it accepts, and the C# type the action takes it as. Gate 3 checks a
/// script's argument against it: <c>Line 5: parameter card: is os, cpu or message, not gpu.</c>. A parameter is one of a
/// closed set of words, a number of seconds, a text, or a list or record an action's own typed reader reads
/// (<see cref="Read{T}"/>); a parameter that goes only with one word of another parameter (the message of
/// <c>card: message</c>) is needed with that word and refused without it. Its messages name it, or the part of it refused,
/// as <c>parameter &lt;path&gt;:</c> and a refused value bare, as the script wrote it.
/// </summary>
internal sealed class ActionParameter
{
    // The highest frequency a 48 kHz audio context can play is below half its rate.
    private const int Nyquist = 24000;

    // The longest duration a number of seconds may give: a TimeSpan's whole range, in seconds.
    private static readonly decimal MostSeconds = (decimal)TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerSecond;

    private readonly Func<ArgumentLiteral, object> _read;

    private ActionParameter(string name, Type type, Func<ArgumentLiteral, object> read, ParameterCondition? condition)
    {
        Name = name;
        Type = type;
        _read = read;
        Condition = condition;
    }

    // A parameter of one literal: the value it is converted to, or null and the refusal of what it is not.
    private ActionParameter(string name, Type type, Func<ScriptValue, object?> convert, Func<ScriptValue, string> refusal, ParameterCondition? condition)
        : this(name, type, literal => convert(literal.Value) ?? throw literal.Refusal(refusal(literal.Value)), condition)
    {
    }

    /// <summary>Gets the parameter's name, as the script writes it under <c>with</c>.</summary>
    internal string Name { get; }

    /// <summary>Gets the C# type the action takes the parameter as.</summary>
    internal Type Type { get; }

    /// <summary>
    /// Gets the word of another parameter this one goes only with, or <see langword="null"/> when the parameter is always
    /// needed.
    /// </summary>
    internal ParameterCondition? Condition { get; }

    /// <summary>Gets the parameter as a message names it: <c>parameter card:</c>.</summary>
    internal string Called => $"parameter {Key}";

    /// <summary>Gets the parameter's name as the script writes it before its value: <c>card:</c>.</summary>
    internal string Key => $"{Name}:";

    /// <summary>Makes a parameter that accepts one of a closed set of words.</summary>
    /// <typeparam name="T">The C# type the action takes it as.</typeparam>
    /// <param name="name">The parameter's name.</param>
    /// <param name="choices">Each word and its value, in the order a message lists them.</param>
    /// <returns>The parameter.</returns>
    internal static ActionParameter Choice<T>(string name, params (string Word, T Value)[] choices)
        where T : notnull
    {
        ActionChoice[] words = [.. choices.Select(choice => new ActionChoice(choice.Word, choice.Value))];
        return new(
            name,
            typeof(T),
            value => value.Kind == ScriptValueKind.Text
                ? words.FirstOrDefault(item => string.Equals(item.Word, value.ToString(), StringComparison.Ordinal))?.Value
                : null,
            Refused(Words.Or([.. words.Select(item => item.Word)])),
            condition: null);
    }

    /// <summary>
    /// Makes a parameter that accepts a number of seconds greater than zero, such as <c>3</c> or <c>0.1</c>, that is a
    /// duration: at least one tick, and no longer than a duration can be.
    /// </summary>
    /// <param name="name">The parameter's name.</param>
    /// <returns>The parameter, taken as a <see cref="TimeSpan"/>.</returns>
    internal static ActionParameter Seconds(string name) => new(
        name,
        typeof(TimeSpan),
        value => value.Kind == ScriptValueKind.Number && decimal.Parse(value.ToString(), CultureInfo.InvariantCulture) is var seconds
            && seconds > 0 && seconds <= MostSeconds && (long)(seconds * TimeSpan.TicksPerSecond) is > 0 and var ticks
                ? TimeSpan.FromTicks(ticks)
                : null,
        value => value.Kind == ScriptValueKind.Number && decimal.Parse(value.ToString(), CultureInfo.InvariantCulture) > MostSeconds
            ? string.Create(CultureInfo.InvariantCulture, $"is at most {MostSeconds:0} seconds, not {value.Describe()}")
            : Refused("a number greater than 0")(value),
        condition: null);

    /// <summary>
    /// Makes a parameter that accepts a number of seconds of zero or more, such as an offset <c>0</c> or <c>2.5</c>, that is
    /// a duration no longer than a duration can be.
    /// </summary>
    /// <param name="name">The parameter's name.</param>
    /// <returns>The parameter, taken as a <see cref="TimeSpan"/>.</returns>
    internal static ActionParameter Offset(string name) => new(
        name,
        typeof(TimeSpan),
        value => Number(value) is { } seconds && seconds >= 0 && seconds <= MostSeconds
            ? TimeSpan.FromTicks((long)(seconds * TimeSpan.TicksPerSecond))
            : null,
        value => Number(value) > MostSeconds
            ? string.Create(CultureInfo.InvariantCulture, $"is at most {MostSeconds:0} seconds, not {value.Describe()}")
            : Refused("a number of 0 or more")(value),
        condition: null);

    /// <summary>Makes a parameter that accepts an amplitude: a number greater than 0 and at most 1.</summary>
    /// <param name="name">The parameter's name.</param>
    /// <returns>The parameter, taken as a <see cref="double"/>.</returns>
    internal static ActionParameter Level(string name) => new(
        name,
        typeof(double),
        value => Number(value) is { } level && level > 0 && level <= 1 ? (double)level : null,
        Refused("a number greater than 0 and at most 1"),
        condition: null);

    /// <summary>
    /// Makes a parameter that accepts a frequency in hertz a 48 kHz audio context can play: greater than 0 and below its
    /// Nyquist limit, 24000.
    /// </summary>
    /// <param name="name">The parameter's name.</param>
    /// <returns>The parameter, taken as a <see cref="double"/>.</returns>
    internal static ActionParameter Hertz(string name) => new(
        name,
        typeof(double),
        value => Number(value) is { } hertz && hertz > 0 && hertz < Nyquist ? (double)hertz : null,
        Refused(string.Create(CultureInfo.InvariantCulture, $"a number greater than 0 and below {Nyquist}")),
        condition: null);

    /// <summary>Makes a parameter that accepts <c>true</c> or <c>false</c>.</summary>
    /// <param name="name">The parameter's name.</param>
    /// <returns>The parameter, taken as a <see cref="bool"/>.</returns>
    internal static ActionParameter Truth(string name) => new(
        name,
        typeof(bool),
        value => value.Kind == ScriptValueKind.Truth ? ScriptValue.IsTrue(value, name) : null,
        Refused("true or false"),
        condition: null);

    /// <summary>Makes a parameter that accepts a text that is not empty.</summary>
    /// <param name="name">The parameter's name.</param>
    /// <returns>The parameter, taken as a <see cref="string"/>.</returns>
    internal static ActionParameter Text(string name) => new(name, typeof(string), NotEmpty, TextRefusal, condition: null);

    /// <summary>Makes a parameter that accepts a text that is not empty, needed only with one word of another parameter.</summary>
    /// <param name="name">The parameter's name.</param>
    /// <param name="condition">The word of another parameter this one goes only with.</param>
    /// <returns>The parameter, taken as a <see cref="string"/>.</returns>
    internal static ActionParameter Text(string name, ParameterCondition condition) => new(name, typeof(string), NotEmpty, TextRefusal, condition);

    /// <summary>
    /// Makes a parameter that accepts a plain name: one or more letters, digits, <c>-</c> and <c>.</c>, such as
    /// <c>first-measured</c> or <c>first-measured.started</c>, so a run-output line can print it as it is, with no quoting.
    /// </summary>
    /// <param name="name">The parameter's name.</param>
    /// <returns>The parameter, taken as a <see cref="string"/>.</returns>
    internal static ActionParameter Plain(string name) => new(
        name,
        typeof(string),
        value => NotEmpty(value) is { } text && text.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '.') ? text : null,
        PlainRefusal,
        condition: null);

    /// <summary>
    /// Makes a parameter whose literal (a scalar, list or record) the action's own typed reader reads, refusing what it does
    /// not accept with the literal's path and line (<see cref="ArgumentLiteral"/>).
    /// </summary>
    /// <typeparam name="T">The C# type the action takes it as.</typeparam>
    /// <param name="name">The parameter's name.</param>
    /// <param name="read">The reader: the value, or a <see cref="ScriptException"/> from the literal it refuses.</param>
    /// <returns>The parameter.</returns>
    internal static ActionParameter Read<T>(string name, Func<ArgumentLiteral, T> read)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(read);
        return new(name, typeof(T), literal => read(literal), condition: null);
    }

    /// <summary>Turns a script's argument into the value the action is called with.</summary>
    /// <param name="argument">The argument.</param>
    /// <returns>The value.</returns>
    /// <exception cref="ScriptException">The argument, or a part of it, is not a value the parameter accepts (gate 3).</exception>
    internal object Convert(CallArgument argument) => ValueOf(ArgumentLiteral.Of(argument));

    /// <summary>
    /// Reads a literal, or a part of one, as this parameter reads its argument: the same values accepted and the same
    /// refusals, named by the literal's own path (a field of a record in a list reads as its top-level kin does).
    /// </summary>
    /// <param name="literal">The literal.</param>
    /// <returns>The value.</returns>
    /// <exception cref="ScriptException">The literal is not a value the parameter accepts (gate 3).</exception>
    internal object ValueOf(ArgumentLiteral literal) => _read(literal);

    // A number value as a decimal, or null for any other value.
    private static decimal? Number(ScriptValue value) =>
        value.Kind == ScriptValueKind.Number ? decimal.Parse(value.ToString(), CultureInfo.InvariantCulture) : null;

    // A text that is not empty, as it was written.
    private static string? NotEmpty(ScriptValue value) => value.Kind == ScriptValueKind.Text && value.ToString().Length > 0 ? value.ToString() : null;

    // An empty text is "empty"; any other value is not a text.
    private static string TextRefusal(ScriptValue value) => value.Kind == ScriptValueKind.Text ? "is empty" : Refused("a text")(value);

    // A plain name's refusal: an empty text is "empty", another text names its wrong characters' value ("is a name of letters,
    // digits, - and ., not the tone"), and a value that is not a text says what it is instead, so an unquoted 4, which YAML
    // reads as a number, is not refused as if its digits were wrong.
    private static string PlainRefusal(ScriptValue value) => value.Kind switch
    {
        ScriptValueKind.Text when value.ToString().Length == 0 => "is empty",
        ScriptValueKind.Text => Refused("a name of letters, digits, - and .")(value),
        ScriptValueKind.Number => $"must be a plain name of letters, digits, - and .; {value.Describe()} is a number",
        ScriptValueKind.Truth => $"must be a plain name of letters, digits, - and .; {value.Describe()} is a true/false value",
        _ => $"must be a plain name of letters, digits, - and .; it is {value.Describe()}",
    };

    // The refusal of a value a parameter does not accept: "is os, cpu or message, not gpu", the value bare.
    private static Func<ScriptValue, string> Refused(string accepts) =>
        value => $"is {accepts}, not {value.Describe()}";
}
