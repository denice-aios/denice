// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using Denice.Composition;
using Denice.Scripting.Run;
using Denice.Scripting.Script;

namespace Denice.Scripting.Actions;

/// <summary>
/// One action a script may <c>call</c>: its name, its parameters, the call on a registered service the step becomes
/// (<see cref="Call"/>, an expression the compiled script invokes with the service it gets from the lookup at that step,
/// <see cref="Service"/>, then constant arguments), and its stage lines. The call's last parameter is the run's stop token;
/// it returns when the action is done. A parameter that goes only with one word of another
/// (<see cref="ActionParameter.Condition"/>) is <see langword="null"/> when the call is without that word.
/// </summary>
internal sealed class ScriptAction
{
    private readonly Func<IReadOnlyList<object?>, StepWords> _words;

    private ScriptAction(string name, IReadOnlyList<ActionParameter> parameters, LambdaExpression service, LambdaExpression call, Func<IReadOnlyList<object?>, StepWords> words)
    {
        Name = name;
        Parameters = parameters;
        Service = service;
        Call = call;
        _words = words;
    }

    /// <summary>Gets the action's name, such as <c>diagnostics.show</c>.</summary>
    internal string Name { get; }

    /// <summary>Gets the action's parameters, in the order the method takes them.</summary>
    internal IReadOnlyList<ActionParameter> Parameters { get; }

    /// <summary>Gets how the step gets the service its call is on: <c>ServiceLookup.Get</c>, at the step, every time.</summary>
    internal LambdaExpression Service { get; }

    /// <summary>Gets the call a step becomes: the service, the parameters' values, then the run's stop token.</summary>
    internal LambdaExpression Call { get; }

    /// <summary>Makes an action that takes no parameter.</summary>
    /// <typeparam name="TService">The registered service the call is on.</typeparam>
    /// <param name="name">The action's name.</param>
    /// <param name="call">The call: the service, then the run's stop token.</param>
    /// <param name="words">The stage lines.</param>
    /// <returns>The action.</returns>
    internal static ScriptAction Of<TService>(string name, Expression<Action<TService, CancellationToken>> call, StepWords words)
        where TService : class => new(name, [], Lookup<TService>(), call, _ => words);

    /// <summary>Makes an action that takes one parameter.</summary>
    /// <typeparam name="TService">The registered service the call is on.</typeparam>
    /// <typeparam name="T">The parameter's C# type.</typeparam>
    /// <param name="name">The action's name.</param>
    /// <param name="parameter">The parameter.</param>
    /// <param name="call">The call: the service, the parameter's value, then the run's stop token.</param>
    /// <param name="words">The stage lines for a value.</param>
    /// <returns>The action.</returns>
    internal static ScriptAction Of<TService, T>(string name, ActionParameter parameter, Expression<Action<TService, T, CancellationToken>> call, Func<T, StepWords> words)
        where TService : class
        where T : notnull => new(name, [parameter], Lookup<TService>(), call, arguments => words((T)arguments[0]!));

    /// <summary>Makes an action that takes two parameters, the second going only with one word of the first.</summary>
    /// <typeparam name="TService">The registered service the call is on.</typeparam>
    /// <typeparam name="T">The first parameter's C# type.</typeparam>
    /// <param name="name">The action's name.</param>
    /// <param name="first">The first parameter.</param>
    /// <param name="second">The second parameter, whose condition names the first.</param>
    /// <param name="call">The call: the service, the two values, then the run's stop token.</param>
    /// <param name="words">The stage lines for the two values.</param>
    /// <returns>The action.</returns>
    internal static ScriptAction Of<TService, T>(string name, ActionParameter first, ActionParameter second, Expression<Action<TService, T, string?, CancellationToken>> call, Func<T, string?, StepWords> words)
        where TService : class
        where T : notnull => new(name, [first, second], Lookup<TService>(), call, arguments => words((T)arguments[0]!, (string?)arguments[1]));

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

        return new BoundCall(this, values, _words(values));
    }

    // Gets the service from the lookup where the step uses it, so a swapped registration reaches the next step.
    private static Expression<Func<TService>> Lookup<TService>()
        where TService : class => () => ServiceLookup.Get<TService>();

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
            : parameter.Convert(argument.Value, argument.Line);
    }

    // The parameters the action takes, as a refusal of a stranger names them: "parameters card: and message:".
    private string Takes() => Parameters.Count switch
    {
        0 => "no parameters",
        1 => Parameters[0].Called,
        _ => $"parameters {Words.And([.. Parameters.Select(parameter => parameter.Key)])}",
    };
}
