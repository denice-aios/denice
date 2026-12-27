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
/// last parameter is the run's stop token; it returns when the action is done. An action that uses its execution's own
/// data (<see cref="TakesRun"/>) takes the run first, supplied by the executor, never by the script. A parameter that goes
/// only with one word of another (<see cref="ActionParameter.Condition"/>) is <see langword="null"/> when the call is
/// without that word.
/// </summary>
internal sealed class ScriptAction
{
    private readonly Delegate _method;
    private readonly Func<IReadOnlyList<object?>, StepWords> _words;

    private readonly Func<IReadOnlyList<object?>, object>? _record;

    private ScriptAction(string name, IReadOnlyList<ActionParameter> parameters, Delegate method, Func<IReadOnlyList<object?>, StepWords> words, bool takesRun = false)
    {
        Name = name;
        Parameters = parameters;
        _method = method;
        _words = words;
        TakesRun = takesRun;
        ArgumentTypes = [.. parameters.Select(parameter => parameter.Type)];
    }

    // An action whose parameters make one request record the method takes.
    private ScriptAction(string name, IReadOnlyList<ActionParameter> parameters, Type record, Func<IReadOnlyList<object?>, object> make, Delegate method, Func<IReadOnlyList<object?>, StepWords> words)
        : this(name, parameters, method, words, takesRun: true)
    {
        _record = make;
        ArgumentTypes = [record];
    }

    /// <summary>Gets the action's name, such as <c>diagnostics.show</c>.</summary>
    internal string Name { get; }

    /// <summary>Gets the action's parameters, in the order the method takes them.</summary>
    internal IReadOnlyList<ActionParameter> Parameters { get; }

    /// <summary>
    /// Gets a value indicating whether the method takes the run first (<see cref="ScriptRun"/>): its execution's identifier,
    /// marks, component watches and shutdown request, fresh for every run of the same built script.
    /// </summary>
    internal bool TakesRun { get; }

    /// <summary>
    /// Gets the C# types of the values a bound call gives the method, in order (<see cref="BoundCall.Arguments"/>): one per
    /// parameter, or the one request record an action whose parameters make one takes.
    /// </summary>
    internal IReadOnlyList<Type> ArgumentTypes { get; }

    /// <summary>Gets the object the method is called on, or <see langword="null"/> for a static method.</summary>
    internal object? Target => _method.Target;

    /// <summary>Gets the method a call becomes.</summary>
    internal MethodInfo Method => _method.Method;

    /// <summary>Makes an action that takes no parameter.</summary>
    /// <param name="name">The action's name.</param>
    /// <param name="method">The method: the run's stop token.</param>
    /// <param name="words">The stage lines.</param>
    /// <returns>The action.</returns>
    internal static ScriptAction Of(string name, Action<CancellationToken> method, StepWords words) =>
        new(name, [], method, _ => words);

    /// <summary>Makes an action that takes one parameter.</summary>
    /// <typeparam name="T">The parameter's C# type.</typeparam>
    /// <param name="name">The action's name.</param>
    /// <param name="parameter">The parameter.</param>
    /// <param name="method">The method: the parameter's value, then the run's stop token.</param>
    /// <param name="words">The stage lines for a value.</param>
    /// <returns>The action.</returns>
    internal static ScriptAction Of<T>(string name, ActionParameter parameter, Action<T, CancellationToken> method, Func<T, StepWords> words)
        where T : notnull => new(name, [parameter], method, arguments => words((T)arguments[0]!));

    /// <summary>Makes an action that takes two parameters, the second going only with one word of the first.</summary>
    /// <typeparam name="T">The first parameter's C# type.</typeparam>
    /// <param name="name">The action's name.</param>
    /// <param name="first">The first parameter.</param>
    /// <param name="second">The second parameter, whose condition names the first.</param>
    /// <param name="method">The method: the two values, then the run's stop token.</param>
    /// <param name="words">The stage lines for the two values.</param>
    /// <returns>The action.</returns>
    internal static ScriptAction Of<T>(string name, ActionParameter first, ActionParameter second, Action<T, string?, CancellationToken> method, Func<T, string?, StepWords> words)
        where T : notnull => new(name, [first, second], method, arguments => words((T)arguments[0]!, (string?)arguments[1]));

    /// <summary>Makes an action that takes no parameter and uses its run.</summary>
    /// <param name="name">The action's name.</param>
    /// <param name="method">The method: the run, then its stop token.</param>
    /// <param name="words">The stage lines.</param>
    /// <returns>The action.</returns>
    internal static ScriptAction Of(string name, Action<ScriptRun, CancellationToken> method, StepWords words) =>
        new(name, [], method, _ => words, takesRun: true);

    /// <summary>Makes an action that takes one parameter and uses its run.</summary>
    /// <typeparam name="T">The parameter's C# type.</typeparam>
    /// <param name="name">The action's name.</param>
    /// <param name="parameter">The parameter.</param>
    /// <param name="method">The method: the run, the parameter's value, then the run's stop token.</param>
    /// <param name="words">The stage lines for a value.</param>
    /// <returns>The action.</returns>
    internal static ScriptAction Of<T>(string name, ActionParameter parameter, Action<ScriptRun, T, CancellationToken> method, Func<T, StepWords> words)
        where T : notnull => new(name, [parameter], method, arguments => words((T)arguments[0]!), takesRun: true);

    /// <summary>Makes an action that takes two parameters.</summary>
    /// <typeparam name="T1">The first parameter's C# type.</typeparam>
    /// <typeparam name="T2">The second parameter's C# type.</typeparam>
    /// <param name="name">The action's name.</param>
    /// <param name="first">The first parameter.</param>
    /// <param name="second">The second parameter.</param>
    /// <param name="method">The method: the two values, then the run's stop token.</param>
    /// <param name="words">The stage lines for the two values.</param>
    /// <returns>The action.</returns>
    internal static ScriptAction Of<T1, T2>(string name, ActionParameter first, ActionParameter second, Action<T1, T2, CancellationToken> method, Func<T1, T2, StepWords> words)
        where T1 : notnull
        where T2 : notnull => new(name, [first, second], method, arguments => words((T1)arguments[0]!, (T2)arguments[1]!));

    /// <summary>Makes an action that takes two parameters and uses its run.</summary>
    /// <typeparam name="T1">The first parameter's C# type.</typeparam>
    /// <typeparam name="T2">The second parameter's C# type.</typeparam>
    /// <param name="name">The action's name.</param>
    /// <param name="first">The first parameter.</param>
    /// <param name="second">The second parameter.</param>
    /// <param name="method">The method: the run, the two values, then the run's stop token.</param>
    /// <param name="words">The stage lines for the two values.</param>
    /// <returns>The action.</returns>
    internal static ScriptAction Of<T1, T2>(string name, ActionParameter first, ActionParameter second, Action<ScriptRun, T1, T2, CancellationToken> method, Func<T1, T2, StepWords> words)
        where T1 : notnull
        where T2 : notnull => new(name, [first, second], method, arguments => words((T1)arguments[0]!, (T2)arguments[1]!), takesRun: true);

    /// <summary>
    /// Makes an action whose parameters, all needed, make one request record (such as a tone's name, frequency, length,
    /// level, channel and timeout), and that uses its run. Each parameter is read and refused as any action's; the record
    /// is made from their values, in the parameters' order.
    /// </summary>
    /// <typeparam name="T">The request record.</typeparam>
    /// <param name="name">The action's name.</param>
    /// <param name="parameters">The parameters, in the order <paramref name="make"/> takes their values.</param>
    /// <param name="make">Makes the record from the parameters' values.</param>
    /// <param name="method">The method: the run, the record, then the run's stop token.</param>
    /// <param name="words">The stage lines for a record.</param>
    /// <returns>The action.</returns>
    internal static ScriptAction Of<T>(string name, IReadOnlyList<ActionParameter> parameters, Func<IReadOnlyList<object?>, T> make, Action<ScriptRun, T, CancellationToken> method, Func<T, StepWords> words)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(make);
        return new(name, parameters, typeof(T), values => make(values), method, arguments => words((T)arguments[0]!));
    }

    /// <summary>Checks a call's arguments against the parameters (gate 3) and turns them into the method's values.</summary>
    /// <param name="call">The call.</param>
    /// <returns>The bound call.</returns>
    /// <exception cref="ScriptException">An argument is not a parameter, a parameter it needs has no argument, a parameter
    /// is given without the word it goes with, or a value is not one the parameter accepts.</exception>
    internal BoundCall Bind(CallStep call)
    {
        string[] names = [.. Parameters.Select(parameter => parameter.Name)];
        CallArgument? stranger = call.With.FirstOrDefault(argument => !names.Contains(argument.Name, StringComparer.Ordinal));
        if (stranger is not null)
        {
            throw new ScriptException(ScriptGate.Meaning, stranger.Line, $"{Name} takes {Takes()}, not {stranger.Name}:.");
        }

        var values = new List<object?>(Parameters.Count);
        foreach (ActionParameter parameter in Parameters)
        {
            values.Add(Value(call, parameter, values));
        }

        IReadOnlyList<object?> arguments = _record is null ? values : [_record(values)];
        return new BoundCall(this, arguments, _words(arguments));
    }

    // The parameter's value; one that goes only with another's word is needed with it, refused without it, and null then.
    private object? Value(CallStep call, ActionParameter parameter, List<object?> bound)
    {
        CallArgument? argument = call.With.FirstOrDefault(item => string.Equals(item.Name, parameter.Name, StringComparison.Ordinal));
        string needing = Name;
        if (parameter.Condition is { } condition)
        {
            int other = Parameters.Select(item => item.Name).ToList().IndexOf(condition.Parameter);
            if (!Equals(bound[other], condition.Value))
            {
                return argument is null
                    ? null
                    : throw new ScriptException(ScriptGate.Meaning, argument.Line, $"{parameter.Called} is only for {Name} {condition.With}.");
            }

            needing = $"{Name} {condition.With}";
        }

        return argument is null
            ? throw new ScriptException(ScriptGate.Meaning, call.Line, $"{needing} needs {parameter.Called}.")
            : parameter.Convert(argument);
    }

    // The parameters the action takes, as a refusal of a stranger names them: "parameters card: and message:".
    private string Takes() => Parameters.Count switch
    {
        0 => "no parameters",
        1 => Parameters[0].Called,
        _ => $"parameters {Words.And([.. Parameters.Select(parameter => parameter.Key)])}",
    };
}
