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
/// without that word; one a call may leave out (<see cref="ActionParameter.CanLeaveOut"/>) takes its fallback when the call
/// does; one the action names only to refuse (<see cref="Refused"/>) refuses the call that gives it.
/// </summary>
internal sealed class ScriptAction
{
    private readonly Delegate _method;
    private readonly Func<IReadOnlyList<object?>, StepWords> _words;

    private readonly Func<IReadOnlyList<object?>, object>? _record;

    private ScriptAction(string name, IReadOnlyList<ActionParameter> parameters, Delegate method, Func<IReadOnlyList<object?>, StepWords> words, bool takesRun = false, IReadOnlyList<ActionParameter>? refused = null)
    {
        Name = name;
        Parameters = parameters;
        Refused = refused ?? [];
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
    /// Gets the parameters the action names only to refuse (<see cref="ActionParameter.Refusing"/>): never passed to the
    /// method, each refused at the Meaning gate when a call gives it.
    /// </summary>
    internal IReadOnlyList<ActionParameter> Refused { get; }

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

    /// <summary>
    /// Makes an action that takes any number of parameters, some of which a call may leave out, followed by any it names
    /// only to refuse (<see cref="ActionParameter.Refusing"/>), which the method does not take.
    /// </summary>
    /// <param name="name">The action's name.</param>
    /// <param name="parameters">The parameters, in the order the method takes them, then those it names only to refuse.</param>
    /// <param name="method">The method: each taken parameter's value, of its type, then the run's stop token.</param>
    /// <param name="words">The stage lines for the values.</param>
    /// <returns>The action.</returns>
    /// <exception cref="ArgumentException">The method does not take the parameters' types in order, then the stop token;
    /// or a refused parameter comes before a taken one, or is refused by a parameter the action does not take.</exception>
    internal static ScriptAction Of(string name, IReadOnlyList<ActionParameter> parameters, Delegate method, Func<IReadOnlyList<object?>, StepWords> words)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(method);
        ActionParameter[] taken = [.. parameters.TakeWhile(parameter => parameter.RefusedBy is null)];
        ActionParameter[] refused = [.. parameters.Skip(taken.Length)];
        if (refused.Any(parameter => parameter.RefusedBy is null || !taken.Any(other => string.Equals(other.Name, parameter.RefusedBy.By, StringComparison.Ordinal))))
        {
            throw new ArgumentException($"The refused parameters of {name} must come last, each refused by a parameter {name} takes.", nameof(parameters));
        }

        Type[] takes = [.. method.Method.GetParameters().Select(parameter => parameter.ParameterType)];
        bool lined = takes.Length == taken.Length + 1 && takes[^1] == typeof(CancellationToken)
            && taken.Select((parameter, index) => takes[index] == parameter.Type).All(same => same);
        return lined
            ? new ScriptAction(name, taken, method, words, refused: refused)
            : throw new ArgumentException($"The method of {name} does not take its parameters, then the run's stop token.", nameof(method));
    }

    /// <summary>Checks a call's arguments against the parameters (gate 3) and turns them into the method's values.</summary>
    /// <param name="call">The call.</param>
    /// <returns>The bound call.</returns>
    /// <exception cref="ScriptException">An argument is not a parameter, a parameter it needs has no argument, a parameter
    /// is given without the word it goes with, or a value is not one the parameter accepts.</exception>
    internal BoundCall Bind(CallStep call)
    {
        string[] names = [.. Parameters.Concat(Refused).Select(parameter => parameter.Name)];
        CallArgument? stranger = call.With.FirstOrDefault(argument => !names.Contains(argument.Name, StringComparer.Ordinal));
        if (stranger is not null)
        {
            throw new ScriptException(ScriptGate.Meaning, stranger.Line, $"{Name} takes {Takes()}, not {stranger.Name}:.");
        }

        foreach (ActionParameter parameter in Parameters.Where(parameter => parameter.ApartFrom is not null))
        {
            if (Given(call, parameter.Name) is { } argument && Given(call, parameter.ApartFrom!) is not null)
            {
                throw new ScriptException(ScriptGate.Meaning, argument.Line, $"{parameter.Called} is not given with {parameter.ApartFrom}:.");
            }
        }

        var values = new List<object?>(Parameters.Count);
        foreach (ActionParameter parameter in Parameters)
        {
            values.Add(Value(call, parameter, values));
            Refuse(call, parameter, values[^1]);
        }

        IReadOnlyList<object?> arguments = _record is null ? values : [_record(values)];
        return new BoundCall(this, arguments, _words(arguments));
    }

    // The call's argument for a parameter, or null when the call leaves it out.
    private static CallArgument? Given(CallStep call, string name) =>
        call.With.FirstOrDefault(argument => string.Equals(argument.Name, name, StringComparison.Ordinal));

    // Refuses the call when it gives a parameter the action names only to refuse by the parameter just bound, with the
    // reason that parameter's value gives.
    private void Refuse(CallStep call, ActionParameter by, object? value)
    {
        foreach (ActionParameter parameter in Refused.Where(parameter => string.Equals(parameter.RefusedBy!.By, by.Name, StringComparison.Ordinal)))
        {
            if (Given(call, parameter.Name) is { } argument)
            {
                throw new ScriptException(ScriptGate.Meaning, argument.Line, $"{parameter.RefusedBy!.Reason(value)}.");
            }
        }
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

        if (argument is null)
        {
            return parameter.CanLeaveOut ? parameter.Fallback : throw new ScriptException(ScriptGate.Meaning, call.Line, $"{needing} needs {parameter.Called}.");
        }

        return parameter.Convert(argument);
    }

    // The parameters the action takes, as a refusal of a stranger names them: "parameters card: and message:".
    private string Takes() => (Parameters.Count + Refused.Count) switch
    {
        0 => "no parameters",
        1 => Parameters.Concat(Refused).First().Called,
        _ => $"parameters {Words.And([.. Parameters.Concat(Refused).Select(parameter => parameter.Key)])}",
    };
}
