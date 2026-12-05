// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using Denice.Scripting.Actions;
using Denice.Scripting.Script;
using Denice.Scripting.Values;

namespace Denice.Scripting.Run;

/// <summary>
/// Builds a checked script into one expression tree: the script is a <c>Lambda</c> over its run, and <c>run</c> is a
/// <c>Block</c> inside a <c>TryFinally</c> whose finally stops the recording. Each construct is its expression-tree
/// node (<c>Call</c>, <c>Return</c> to the exit label, <c>IfThenElse</c>, <c>Switch</c>, <c>Loop</c> and
/// <c>Break</c>, <c>Constant</c>, <c>Variable</c>, <c>Equal</c>, <c>LessThan</c>, <c>GreaterThan</c>,
/// <c>AndAlso</c>, <c>OrElse</c>, <c>Not</c>), and each step is wrapped so it reports its states. The tree is compiled
/// to its interpreted form, the only form some systems (iOS) have, so it runs the same everywhere.
/// </summary>
internal sealed class ScriptCompiler
{
    private static readonly MethodInfo BeginMethod = Method(typeof(ScriptRun), nameof(ScriptRun.Begin));
    private static readonly MethodInfo LeaveMethod = Method(typeof(ScriptRun), nameof(ScriptRun.Leave));
    private static readonly MethodInfo FailMethod = Method(typeof(ScriptRun), nameof(ScriptRun.Fail));
    private static readonly MethodInfo SkipMethod = Method(typeof(ScriptRun), nameof(ScriptRun.Skip));
    private static readonly MethodInfo NextTurnMethod = Method(typeof(ScriptRun), nameof(ScriptRun.NextTurn));
    private static readonly MethodInfo EndMethod = Method(typeof(ScriptRun), nameof(ScriptRun.End));
    private static readonly MethodInfo FaultMethod = Method(typeof(ScriptRun), nameof(ScriptRun.Fault));
    private static readonly MethodInfo FinishMethod = Method(typeof(ScriptRun), nameof(ScriptRun.Finish));
    private static readonly PropertyInfo StoppingProperty = typeof(ScriptRun).GetProperty(nameof(ScriptRun.Stopping))!;
    private static readonly MethodInfo SameMethod = Method(typeof(ScriptValue), nameof(ScriptValue.Same));
    private static readonly MethodInfo LessMethod = Method(typeof(ScriptValue), nameof(ScriptValue.Less));
    private static readonly MethodInfo GreaterMethod = Method(typeof(ScriptValue), nameof(ScriptValue.Greater));
    private static readonly MethodInfo IsTrueMethod = Method(typeof(ScriptValue), nameof(ScriptValue.IsTrue));
    private static readonly MethodInfo TruthMethod = Method(typeof(ScriptValue), nameof(ScriptValue.Truth));
    private static readonly MethodInfo ItemsOfMethod = Method(typeof(ScriptValue), nameof(ScriptValue.ItemsOf));
    private static readonly MethodInfo MemberOfMethod = Method(typeof(ScriptValue), nameof(ScriptValue.MemberOf));
    private static readonly MethodInfo ReadFactMethod = Method(typeof(IScriptFacts), nameof(IScriptFacts.Read));
    private static readonly MethodInfo FactValueMethod = Method(typeof(FactReading), nameof(FactReading.ValueOf));

    private readonly ParameterExpression _run = Expression.Parameter(typeof(ScriptRun), "run");
    private readonly LabelTarget _exit = Expression.Label("exit");
    private readonly Dictionary<string, ParameterExpression> _variables = new(StringComparer.Ordinal);
    private readonly IReadOnlyDictionary<CallStep, BoundCall> _calls;
    private readonly IScriptFacts _facts;

    private ScriptCompiler(IReadOnlyDictionary<CallStep, BoundCall> calls, IScriptFacts facts)
    {
        _calls = calls;
        _facts = facts;
    }

    /// <summary>Builds a script that passed the four gates.</summary>
    /// <param name="script">The script.</param>
    /// <param name="calls">Each call, bound to its action and values at gate 3.</param>
    /// <param name="facts">The facts the script reads.</param>
    /// <returns>The built script, compiled to its interpreted form.</returns>
    internal static ScriptProgram Compile(ScriptDocument script, IReadOnlyDictionary<CallStep, BoundCall> calls, IScriptFacts facts)
    {
        var compiler = new ScriptCompiler(calls, facts);
        CompiledSteps run = compiler.Steps(script.Run);
        return new ScriptProgram(compiler.Lambda(run.Body).Compile(preferInterpretation: true), run.Plans);
    }

    private static MethodInfo Method(Type type, string name) =>
        type.GetMethod(name) ?? throw new MissingMethodException(type.Name, name);

    // The run: its steps, a catch that marks the run Failed or Stopped, and the finally that stops the recording. end
    // returns to the exit label after the finally.
    private Expression<Action<ScriptRun>> Lambda(Expression steps)
    {
        ParameterExpression error = Expression.Variable(typeof(Exception), "error");
        Expression body = Expression.Block(
            Expression.TryFinally(
                Expression.TryCatch(steps, Expression.Catch(error, Expression.Call(_run, FaultMethod, error))),
                Expression.Call(_run, FinishMethod)),
            Expression.Label(_exit));
        return Expression.Lambda<Action<ScriptRun>>(body, _run);
    }

    private CompiledSteps Steps(IReadOnlyList<ScriptStep> steps)
    {
        CompiledStep[] compiled = [.. steps.Select(Step)];
        Expression body = compiled.Length == 0 ? Expression.Empty() : Expression.Block(typeof(void), compiled.Select(step => step.Body));
        return new CompiledSteps(body, [.. compiled.Select(step => step.Plan)]);
    }

    // One step, wrapped so it reports its states: Begin (Running), then the construct, then Leave (Passed); Fail
    // (Failed or Stopped, with the reason) when it throws, and the error goes on to the steps around it.
    private CompiledStep Step(ScriptStep step)
    {
        StepParts parts = step switch
        {
            CallStep call => Call(call),
            EndStep => End(),
            IfStep choice => If(choice),
            SwitchStep choice => Switch(choice),
            ForEachStep loop => ForEach(loop),
            WhileStep loop => While(loop),
            _ => throw new ArgumentOutOfRangeException(nameof(step), step.GetType().Name, "Not a command."),
        };
        var plan = new StepPlan(step.Line, parts.Command, parts.Words, parts.Children);
        ConstantExpression planned = Expression.Constant(plan);
        ParameterExpression error = Expression.Variable(typeof(Exception), "error");
        Expression body = Expression.Block(
            Expression.Call(_run, BeginMethod, planned),
            Expression.TryCatchFinally(
                parts.Body,
                Expression.Call(_run, LeaveMethod, planned),
                Expression.Catch(error, Expression.Block(Expression.Call(_run, FailMethod, planned, error), Expression.Rethrow()))));
        return new CompiledStep(body, plan);
    }

    // call: the action's method on its object, with constant arguments and the run's stop token.
    private StepParts Call(CallStep call)
    {
        BoundCall bound = _calls[call];
        ScriptAction action = bound.Action;
        IEnumerable<Expression> arguments = bound.Arguments
            .Select((value, index) => (Expression)Expression.Constant(value, action.Parameters[index].Type))
            .Append(Expression.Property(_run, StoppingProperty));
        Expression? target = action.Target is null ? null : Expression.Constant(action.Target);
        string with = string.Concat(call.With.Select(argument => $" {argument.Name}: {argument.Value}"));
        return new StepParts(Expression.Call(target, action.Method, arguments), $"{call.Action}{with}", bound.Words, []);
    }

    // end: the run ends here; the finally stops the recording.
    private StepParts End() => new(
        Expression.Block(Expression.Call(_run, EndMethod), Expression.Return(_exit)),
        "end",
        new StepWords(ScriptRun.StoppingTheRecording, "The recording stopped"),
        []);

    // if: the branch not taken is Skipped.
    private StepParts If(IfStep choice)
    {
        CompiledSteps then = Steps(choice.Then);
        CompiledSteps otherwise = Steps(choice.Else);
        Expression body = Expression.IfThenElse(
            Truth(choice.Test, "test"),
            Expression.Block(Skip(otherwise.Plans), then.Body),
            Expression.Block(Skip(then.Plans), otherwise.Body));
        return new StepParts(body, "if", new StepWords("Checking the test", "The test is checked"), [.. then.Plans, .. otherwise.Plans]);
    }

    // switch: the first case whose match holds the value runs, or default; every other case is Skipped.
    private StepParts Switch(SwitchStep choice)
    {
        CompiledSteps[] cases = [.. choice.Cases.Select(item => Steps(item.Do))];
        CompiledSteps fallback = Steps(choice.Default);
        StepPlan[] all = [.. cases.SelectMany(item => item.Plans), .. fallback.Plans];
        SwitchCase[] arms = [.. choice.Cases.Select((item, index) => Expression.SwitchCase(
            Expression.Block(Skip([.. all.Except(cases[index].Plans)]), cases[index].Body),
            item.Match.Select(match => Expression.Constant(match.Value, typeof(ScriptValue)))))];
        Expression body = Expression.Switch(
            typeof(void),
            Value(choice.On),
            Expression.Block(Skip([.. all.Except(fallback.Plans)]), fallback.Body),
            SameMethod,
            arms);
        return new StepParts(body, "switch", new StepWords("Choosing a case", "The case is done"), all);
    }

    // for-each: once per item of the list, with the item in its variable; Break when the list is done.
    private StepParts ForEach(ForEachStep loop)
    {
        ParameterExpression items = Expression.Variable(typeof(ScriptValue[]), "items");
        ParameterExpression index = Expression.Variable(typeof(int), "index");
        ParameterExpression item = Expression.Variable(typeof(ScriptValue), loop.As);
        LabelTarget done = Expression.Label("done");
        _variables.Add(loop.As, item);
        CompiledSteps steps = Steps(loop.Do);
        _variables.Remove(loop.As);
        Expression turn = Expression.Block(
            Expression.IfThen(Expression.GreaterThanOrEqual(index, Expression.ArrayLength(items)), Expression.Break(done)),
            Expression.Call(_run, NextTurnMethod),
            Expression.Assign(item, Expression.ArrayIndex(items, index)),
            steps.Body,
            Expression.PostIncrementAssign(index));

        // A for-each inside a loop runs again; it sets its list and index itself each time rather than rely on a block's
        // variables starting empty on every entry.
        Expression[] loopParts =
        [
            Expression.Assign(items, Expression.Call(ItemsOfMethod, Value(loop.In), Expression.Constant("in"))),
            Expression.Assign(index, Expression.Constant(0)),
            Expression.Loop(turn, done),
        ];
        Expression body = Expression.Block([items, index, item], loopParts);
        return new StepParts(body, $"for-each {loop.As}", new StepWords($"Going through each {loop.As}", $"Every {loop.As} is done"), steps.Plans);
    }

    // while: its steps each turn while the test holds; Break when it does not. Stop ends it at the next turn.
    private StepParts While(WhileStep loop)
    {
        LabelTarget done = Expression.Label("done");
        CompiledSteps steps = Steps(loop.Do);
        Expression body = Expression.Loop(
            Expression.IfThenElse(
                Truth(loop.Test, "test"),
                Expression.Block(Expression.Call(_run, NextTurnMethod), steps.Body),
                Expression.Break(done)),
            done);
        return new StepParts(body, "while", new StepWords("Repeating while the test holds", "The test no longer holds"), steps.Plans);
    }

    private Expression Skip(StepPlan[] plans) =>
        plans.Length == 0 ? Expression.Empty() : Expression.Call(_run, SkipMethod, Expression.Constant(plans));

    // A value where the script needs true or false, as a bool.
    private Expression Truth(ScriptExpression value, string part) => value switch
    {
        LiteralExpression { Value.Kind: ScriptValueKind.Truth } literal => Expression.Constant(ScriptValue.IsTrue(literal.Value, part)),
        CompareExpression compare => Compare(compare),
        LogicExpression { Kind: LogicKind.Not } logic => Expression.Not(Truth(logic.Operands[0], Keywords.Of(logic.Kind))),
        LogicExpression { Kind: LogicKind.And } logic => logic.Operands.Select(operand => Truth(operand, Keywords.Of(logic.Kind))).Aggregate(Expression.AndAlso),
        LogicExpression logic => logic.Operands.Select(operand => Truth(operand, Keywords.Of(logic.Kind))).Aggregate(Expression.OrElse),
        _ => Expression.Call(IsTrueMethod, Value(value), Expression.Constant(part)),
    };

    private BinaryExpression Compare(CompareExpression compare)
    {
        Expression left = Value(compare.Left);
        Expression right = Value(compare.Right);
        return compare.Kind switch
        {
            CompareKind.Equal => Expression.Equal(left, right, liftToNull: false, SameMethod),
            CompareKind.Less => Expression.LessThan(left, right, liftToNull: false, LessMethod),
            _ => Expression.GreaterThan(left, right, liftToNull: false, GreaterMethod),
        };
    }

    // A value as a ScriptValue.
    private Expression Value(ScriptExpression value) => value switch
    {
        LiteralExpression literal => Expression.Constant(literal.Value, typeof(ScriptValue)),
        FactExpression fact => Expression.Call(
            FactValueMethod,
            Expression.Call(Expression.Constant(_facts, typeof(IScriptFacts)), ReadFactMethod, Expression.Constant(fact.Name)),
            Expression.Constant(fact.Name)),
        VarExpression variable => Member(variable),
        _ => Expression.Call(TruthMethod, Truth(value, "value")),
    };

    // A variable, then each member of its path in turn: { var: gpu.software }.
    private Expression Member(VarExpression variable)
    {
        Expression value = _variables[variable.Name];
        string path = variable.Name;
        foreach (string member in variable.Members)
        {
            value = Expression.Call(MemberOfMethod, value, Expression.Constant(member), Expression.Constant(path));
            path = $"{path}.{member}";
        }

        return value;
    }

    // A construct's tree, its runner line, its stage lines, and the steps inside it.
    private sealed record StepParts(Expression Body, string Command, StepWords Words, StepPlan[] Children);

    // A step's wrapped tree and its plan.
    private sealed record CompiledStep(Expression Body, StepPlan Plan);

    // A list of steps as one block, and their plans in order.
    private sealed record CompiledSteps(Expression Body, StepPlan[] Plans);
}
