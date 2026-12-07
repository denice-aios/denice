// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Denice.Scripting.Values;

namespace Denice.Scripting.Actions;

/// <summary>
/// One parameter of an action: its name, the values it accepts, and the C# type the action takes it as. Gate 3 checks a
/// script's argument against it: <c>Line 5: parameter card: is os, cpu or message, not gpu.</c>. A parameter is one of a
/// closed set of words, a number of seconds, or a text; a parameter that goes only with one word of another parameter (the
/// message of <c>card: message</c>) is needed with that word and refused without it. Its messages name it as
/// <c>parameter &lt;name&gt;:</c> and a refused value bare, as the script wrote it.
/// </summary>
internal sealed class ActionParameter
{
    private readonly Func<ScriptValue, object?> _convert;
    private readonly Func<ScriptValue, string> _refusal;

    private ActionParameter(string name, Type type, Func<ScriptValue, object?> convert, Func<ScriptValue, string> refusal, ParameterCondition? condition)
    {
        Name = name;
        Type = type;
        _convert = convert;
        _refusal = refusal;
        Condition = condition;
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

    /// <summary>Makes a parameter that accepts a number of seconds greater than zero, such as <c>3</c> or <c>0.1</c>.</summary>
    /// <param name="name">The parameter's name.</param>
    /// <returns>The parameter, taken as a <see cref="TimeSpan"/>.</returns>
    internal static ActionParameter Seconds(string name) => new(
        name,
        typeof(TimeSpan),
        value => value.Kind == ScriptValueKind.Number && decimal.Parse(value.ToString(), CultureInfo.InvariantCulture) is var seconds && seconds > 0
            ? TimeSpan.FromSeconds((double)seconds)
            : null,
        Refused("a number greater than 0"),
        condition: null);

    /// <summary>Makes a parameter that accepts a text that is not empty, needed only with one word of another parameter.</summary>
    /// <param name="name">The parameter's name.</param>
    /// <param name="condition">The word of another parameter this one goes only with.</param>
    /// <returns>The parameter, taken as a <see cref="string"/>.</returns>
    internal static ActionParameter Text(string name, ParameterCondition condition) => new(
        name,
        typeof(string),
        value => value.Kind == ScriptValueKind.Text && value.ToString().Length > 0 ? value.ToString() : null,
        value => value.Kind == ScriptValueKind.Text ? "is empty" : Refused("a text")(value),
        condition);

    /// <summary>Turns a script's argument into the value the action is called with.</summary>
    /// <param name="value">The argument's literal.</param>
    /// <param name="line">The argument's line.</param>
    /// <returns>The value.</returns>
    /// <exception cref="ScriptException">The argument is not a value the parameter accepts (gate 3).</exception>
    internal object Convert(ScriptValue value, int line) =>
        _convert(value) ?? throw new ScriptException(ScriptGate.Meaning, line, $"{Called} {_refusal(value)}.");

    // The refusal of a value a parameter does not accept: "is os, cpu or message, not gpu", the value bare.
    private static Func<ScriptValue, string> Refused(string accepts) =>
        value => $"is {accepts}, not {(value.Kind == ScriptValueKind.Text ? value.ToString() : value.Describe())}";
}
