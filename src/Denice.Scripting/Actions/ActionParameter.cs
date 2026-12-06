// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using Denice.Scripting.Values;

namespace Denice.Scripting.Actions;

/// <summary>
/// One parameter of an action: its name, the words it accepts, and the C# type the action takes it as. Gate 3 checks a
/// script's argument against it: <c>Line 5: card is os or cpu, not gpu.</c>.
/// </summary>
internal sealed class ActionParameter
{
    private readonly IReadOnlyList<ActionChoice> _choices;

    private ActionParameter(string name, Type type, IReadOnlyList<ActionChoice> choices)
    {
        Name = name;
        Type = type;
        _choices = choices;
    }

    /// <summary>Gets the parameter's name, as the script writes it under <c>with</c>.</summary>
    internal string Name { get; }

    /// <summary>Gets the C# type the action takes the parameter as.</summary>
    internal Type Type { get; }

    /// <summary>Makes a parameter that accepts one of a closed set of words.</summary>
    /// <typeparam name="T">The C# type the action takes it as.</typeparam>
    /// <param name="name">The parameter's name.</param>
    /// <param name="choices">Each word and its value, in the order a message lists them.</param>
    /// <returns>The parameter.</returns>
    internal static ActionParameter Choice<T>(string name, params (string Word, T Value)[] choices)
        where T : notnull => new(name, typeof(T), [.. choices.Select(choice => new ActionChoice(choice.Word, choice.Value))]);

    /// <summary>Turns a script's argument into the value the action is called with.</summary>
    /// <param name="value">The argument's literal.</param>
    /// <param name="line">The argument's line.</param>
    /// <returns>The value.</returns>
    /// <exception cref="ScriptException">The argument is not one of the parameter's words (gate 3).</exception>
    internal object Convert(ScriptValue value, int line)
    {
        ActionChoice? choice = value.Kind == ScriptValueKind.Text
            ? _choices.FirstOrDefault(item => string.Equals(item.Word, value.ToString(), StringComparison.Ordinal))
            : null;
        return choice?.Value
            ?? throw new ScriptException(ScriptGate.Meaning, line, $"{Name} is {Words.Or([.. _choices.Select(item => item.Word)])}, not {value}.");
    }
}
