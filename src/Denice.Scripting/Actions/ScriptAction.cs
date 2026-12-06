// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Denice.Scripting.Run;
using Denice.Scripting.Script;

namespace Denice.Scripting.Actions;

/// <summary>
/// One action a script may <c>call</c>: its name, its parameters, the C# method the call becomes
/// (<c>Expression.Call</c> to its <see cref="MethodInfo"/> with constant arguments), and its stage lines. The method's
/// last parameter is the run's stop token; it returns when the action is done.
/// </summary>
internal sealed class ScriptAction
{
    private readonly Delegate _method;
    private readonly Func<IReadOnlyList<object>, StepWords> _words;

    private ScriptAction(string name, IReadOnlyList<ActionParameter> parameters, Delegate method, Func<IReadOnlyList<object>, StepWords> words)
    {
        Name = name;
        Parameters = parameters;
        _method = method;
        _words = words;
    }

    /// <summary>Gets the action's name, such as <c>diagnostics.show</c>.</summary>
    internal string Name { get; }

    /// <summary>Gets the action's parameters, in the order the method takes them.</summary>
    internal IReadOnlyList<ActionParameter> Parameters { get; }

    /// <summary>Gets the object the method is called on, or <see langword="null"/> for a static method.</summary>
    internal object? Target => _method.Target;

    /// <summary>Gets the method a call becomes.</summary>
    internal MethodInfo Method => _method.Method;

    /// <summary>Makes an action that takes one parameter.</summary>
    /// <typeparam name="T">The parameter's C# type.</typeparam>
    /// <param name="name">The action's name.</param>
    /// <param name="parameter">The parameter.</param>
    /// <param name="method">The method: the parameter's value, then the run's stop token.</param>
    /// <param name="words">The stage lines for a value.</param>
    /// <returns>The action.</returns>
    internal static ScriptAction Of<T>(string name, ActionParameter parameter, Action<T, CancellationToken> method, Func<T, StepWords> words)
        where T : notnull => new(name, [parameter], method, arguments => words((T)arguments[0]));

    /// <summary>Checks a call's arguments against the parameters (gate 3) and turns them into the method's values.</summary>
    /// <param name="call">The call.</param>
    /// <returns>The bound call.</returns>
    /// <exception cref="ScriptException">An argument is not a parameter, a parameter has no argument, or a value is not
    /// one the parameter accepts.</exception>
    internal BoundCall Bind(CallStep call)
    {
        string[] names = [.. Parameters.Select(parameter => parameter.Name)];
        CallArgument? stranger = call.With.FirstOrDefault(argument => !names.Contains(argument.Name, StringComparer.Ordinal));
        if (stranger is not null)
        {
            throw new ScriptException(ScriptGate.Meaning, stranger.Line, $"{Name} takes {Words.And(names)}, not {stranger.Name}.");
        }

        object[] values = [.. Parameters.Select(parameter => Value(call, parameter))];
        return new BoundCall(this, values, _words(values));
    }

    private object Value(CallStep call, ActionParameter parameter)
    {
        CallArgument argument = call.With.FirstOrDefault(item => string.Equals(item.Name, parameter.Name, StringComparison.Ordinal))
            ?? throw new ScriptException(ScriptGate.Meaning, call.Line, $"{Name} needs {parameter.Name}.");
        return parameter.Convert(argument.Value, argument.Line);
    }
}
