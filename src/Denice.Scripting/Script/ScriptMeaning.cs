// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Scripting.Actions;
using Denice.Scripting.Values;

namespace Denice.Scripting.Script;

/// <summary>
/// Gate 3 (Meaning): every setting the script gives is one it may give, with a value the setting accepts
/// (<see cref="Settings"/>), every action is on the closed action list and its arguments are ones it accepts, every fact is
/// one the facts know, every variable is made by a for-each around it, and every literal is the kind its place needs
/// (true or false for a test; a number or text to order). <c>Line 5: parameter card: is os, cpu or message, not gpu.</c>.
/// </summary>
internal sealed class ScriptMeaning
{
    private readonly ActionCatalogue _actions;
    private readonly Dictionary<CallStep, BoundCall> _calls = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<string> _variables = new(System.StringComparer.Ordinal);

    private ScriptMeaning(ActionCatalogue actions) => _actions = actions;

    /// <summary>Checks a script's meaning.</summary>
    /// <param name="script">The script, past gate 2.</param>
    /// <param name="actions">The closed action list.</param>
    /// <returns>Each call, bound to its action and values.</returns>
    /// <exception cref="ScriptException">Something in the script means nothing here; the message names the line.</exception>
    internal static IReadOnlyDictionary<CallStep, BoundCall> Check(ScriptDocument script, ActionCatalogue actions)
    {
        var meaning = new ScriptMeaning(actions);
        meaning.Steps(script.Run);
        return meaning._calls;
    }

    /// <summary>
    /// Checks the settings a script gives for its run: each is a registered setting, one not read before the script was
    /// loaded, given a value it accepts (<see cref="IScriptSettings.Problem"/>).
    /// </summary>
    /// <param name="script">The script, past gate 2.</param>
    /// <returns>Each setting with its text, in the order written.</returns>
    /// <exception cref="ScriptException">A setting the script may not give, or a value it refuses; the message names the line.</exception>
    internal static IReadOnlyDictionary<Setting, string> Settings(ScriptDocument script)
    {
        var settings = new Dictionary<Setting, string>(ReferenceEqualityComparer.Instance);
        foreach (ScriptSetting given in script.Settings)
        {
            Setting setting = ServiceLookup.Get<ISettingsCatalog>().Find(given.Name)
                ?? throw Meaning(given.Line, $"{ServiceLookup.Get<ISettingsCatalog>().UnknownNameProblem(given.Name)}.");
            if (ServiceLookup.Get<IScriptSettings>().Problem(setting, given.Text) is { } problem)
            {
                throw Meaning(given.Line, $"{problem}.");
            }

            settings.Add(setting, given.Text);
        }

        return settings;
    }

    private static ScriptException Meaning(int line, string sentence) => new(ScriptGate.Meaning, line, sentence);

    private void Steps(IEnumerable<ScriptStep> steps)
    {
        foreach (ScriptStep step in steps)
        {
            Step(step);
        }
    }

    private void Step(ScriptStep step)
    {
        switch (step)
        {
            case CallStep call:
                ScriptAction action = _actions.Find(call.Action) ?? throw Meaning(call.ActionLine, $"{call.Action} is not an action.");
                _calls.Add(call, action.Bind(call));
                break;
            case IfStep { Test: var test }:
                Truth(test, "test");
                break;
            case SwitchStep { On: var on }:
                Value(on);
                break;
            case ForEachStep forEach:
                ForEach(forEach);
                return;
            case WhileStep { Test: var test }:
                Truth(test, "test");
                break;
            default:
                break;
        }

        foreach (IReadOnlyList<ScriptStep> body in step.Bodies)
        {
            Steps(body);
        }
    }

    // The item's variable exists only inside the loop's steps.
    private void ForEach(ForEachStep forEach)
    {
        if (forEach.In is LiteralExpression or CompareExpression or LogicExpression)
        {
            throw Meaning(forEach.In.Line, "in needs a list, like in: { fact: gpus }.");
        }

        Value(forEach.In);
        if (!_variables.Add(forEach.As))
        {
            throw Meaning(forEach.AsLine, $"{forEach.As} is already a variable here; name the item something else.");
        }

        Steps(forEach.Do);
        _variables.Remove(forEach.As);
    }

    private void Value(ScriptExpression value)
    {
        switch (value)
        {
            case FactExpression fact when !ServiceLookup.Get<IScriptFacts>().Knows(fact.Name):
                throw Meaning(fact.Line, $"{fact.Name} is not a fact.");
            case VarExpression variable when !_variables.Contains(variable.Name):
                throw Meaning(variable.Line, $"{variable.Name} is not a variable here; only for-each makes one.");
            case CompareExpression compare:
                Compare(compare);
                break;
            case LogicExpression logic:
                string part = Keywords.Of(logic.Kind);
                foreach (ScriptExpression operand in logic.Operands)
                {
                    Truth(operand, part);
                }

                break;
            default:
                break;
        }
    }

    // less and greater order two numbers or two texts, so a true or false literal cannot be one of them.
    private void Compare(CompareExpression compare)
    {
        LiteralExpression? truth = new[] { compare.Left, compare.Right }.OfType<LiteralExpression>()
            .FirstOrDefault(literal => literal.Value.Kind == ScriptValueKind.Truth);
        if (compare.Kind != CompareKind.Equal && truth is not null)
        {
            throw Meaning(truth.Line, $"{Keywords.Of(compare.Kind)} compares numbers or texts, not {truth.Value}.");
        }

        Value(compare.Left);
        Value(compare.Right);
    }

    // A place that needs true or false: a literal there must be one.
    private void Truth(ScriptExpression value, string part)
    {
        if (value is LiteralExpression literal && literal.Value.Kind != ScriptValueKind.Truth)
        {
            throw Meaning(literal.Line, $"{part} must be true or false, not {literal.Value.Describe()}.");
        }

        Value(value);
    }
}
