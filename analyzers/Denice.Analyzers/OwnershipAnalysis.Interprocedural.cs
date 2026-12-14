// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// How DN0109's flow analysis follows a call into the called body, as CA2000's context-sensitive interprocedural
/// analysis does: only bodies of this compilation that cannot be overridden, at most three method calls and three lambda
/// or local function calls deep; on paths without exceptions, only methods that take or return a value that may be
/// disposable. The body runs from the caller's state with its parameters bound to the arguments, and its exit state
/// becomes the caller's state.
/// </summary>
internal sealed partial class OwnershipAnalysis
{
    private static bool IsLambdaOrLocalFunction(IMethodSymbol method) =>
        method.MethodKind is MethodKind.LambdaMethod or MethodKind.LocalFunction or MethodKind.DelegateInvoke;

    private static void KeepReachable(OwnershipState state, IEnumerable<FlowEntity?> roots)
    {
        // A called method sees only the entities its arguments, its instance and its own instance reach, as CA2000 trims
        // the state it hands a called method.
        FlowEntity[] kept = roots.OfType<FlowEntity>().ToArray();
        foreach (FlowEntity entity in state.Values.Keys.Where(entity => !kept.Any(root => root.Equals(entity) || entity.HasAncestor(root))).ToArray())
        {
            state.Values.Remove(entity);
        }
    }

    private static bool IsOwnedBy(FlowEntity entity, OwnershipFrame frame) =>
        entity.CaptureKey is not null
            ? !entity.Equals(FlowEntity.ForCapture(frame.Graph, default, entity.Type)) && entity.IsCaptureOf(frame.Graph)
            : entity.Symbol is ILocalSymbol or IParameterSymbol && SymbolEqualityComparer.Default.Equals(entity.Symbol.ContainingSymbol, frame.Owner);

    private static PointsTo ParameterIdentity(IParameterSymbol parameter) =>
        PointsTo.To(ObjectLocation.OfSymbol(parameter, parameter.Type, ImmutableStack<IOperation>.Empty), mayBeNull: false);

    private void FollowCall(
        IMethodSymbol method,
        IOperation? instance,
        ImmutableArray<IArgumentOperation> arguments,
        IOperation call,
        bool isLambdaOrLocalFunction,
        IFlowAnonymousFunctionOperation? lambda = null)
    {
        method = method.OriginalDefinition;
        if (!CanFollow(method, isLambdaOrLocalFunction) || GraphFor(method, lambda) is not { } graph || !OwnershipRun.SupportsFlowAnalysis(graph))
        {
            return;
        }

        CallBinding binding = Bind(method, instance, arguments, call, isLambdaOrLocalFunction);
        OwnershipFrame frame = _frame.Call(graph, method, call, binding);
        OwnershipResult result;
        if (_pointsTo is null)
        {
            result = FindPointsTo(_run, frame);
        }
        else
        {
            OwnershipResult pointsTo = _pointsTo.Calls.TryGetValue(call, out OwnershipResult? found) ? found : FindPointsTo(_run, frame);
            result = Analyze(_run, frame, pointsTo);
        }

        _calls[call] = result;
        Dictionary<ObjectLocation, DisposeState> borrowed = BorrowedStates(arguments);
        ApplyCallResult(result, binding, frame);

        // [Borrowed]: what the followed callee does with the object does not count for the caller, which keeps it.
        foreach (KeyValuePair<ObjectLocation, DisposeState> kept in borrowed)
        {
            SetDisposeState(kept.Key, kept.Value);
        }
    }

    private Dictionary<ObjectLocation, DisposeState> BorrowedStates(ImmutableArray<IArgumentOperation> arguments)
    {
        var states = new Dictionary<ObjectLocation, DisposeState>();
        foreach (ObjectLocation location in arguments
            .Where(argument => MarkAt(argument) == OwnershipMark.Borrowed)
            .SelectMany(argument => CachedValue(argument.Value).Locations))
        {
            if (_state.Disposal.TryGetValue(location, out DisposeState? state))
            {
                states[location] = state;
            }
        }

        return states;
    }

    private bool CanFollow(IMethodSymbol method, bool isLambdaOrLocalFunction)
    {
        if (!isLambdaOrLocalFunction && (!_run.Options.Interprocedural || (_run.SkipsCallsWithoutDisposables && !_run.Options.ExceptionPaths && !_types.HandlesPossibleDisposable(method))))
        {
            return false;
        }

        if (method.Locations.All(location => !location.IsInSource) || method.IsAbstract || method.IsVirtual || method.IsOverride || method.IsImplicitlyDeclared)
        {
            return false;
        }

        int lambdaCalls = _frame.Callers.Count(IsLambdaOrLocalFunction);
        int methodCalls = _frame.Callers.Count - lambdaCalls;
        return methodCalls < _run.Options.MaxMethodCallChain && lambdaCalls < _run.Options.MaxLambdaCallChain;
    }

    private ControlFlowGraph? GraphFor(IMethodSymbol method, IFlowAnonymousFunctionOperation? lambda)
    {
        ControlFlowGraph? graph;
        if (lambda is not null)
        {
            graph = _run.GraphOf(lambda);
        }
        else if (method.MethodKind == MethodKind.LocalFunction)
        {
            graph = _frame.Graph.GetLocalFunctionControlFlowGraphInScope(method, _run.CancellationToken);
        }
        else
        {
            graph = _run.GraphOf(method);
        }

        return graph;
    }

    private CallBinding Bind(IMethodSymbol method, IOperation? instance, ImmutableArray<IArgumentOperation> arguments, IOperation call, bool isLambdaOrLocalFunction)
    {
        CallInstance? callInstance = InstanceFor(method, instance, call, isLambdaOrLocalFunction);
        var bound = new Dictionary<IParameterSymbol, CallArgument>(SymbolEqualityComparer.Default);
        bool receiverIsArgument = method.IsExtensionMethod && arguments.Length == method.Parameters.Length - 1;
        if (receiverIsArgument)
        {
            bound.Add(method.Parameters[0], new CallArgument(instance ?? call, instance is null ? PointsTo.Unknown : CachedValue(instance), callInstance?.Entity));
            callInstance = null;
        }

        foreach (IArgumentOperation argument in arguments)
        {
            PointsTo value = CachedValue(argument);
            if (argument.Parameter is not null)
            {
                bound[ParameterFor(argument, method, receiverIsArgument)] = new CallArgument(argument, value, EntityOrNull(argument));
            }

            _unfollowedArguments.Remove(argument);
        }

        OwnershipState state = _state.Clone();
        if (!isLambdaOrLocalFunction && !method.Parameters.Any(parameter => parameter.Type.TypeKind == TypeKind.Delegate))
        {
            KeepReachable(state, bound.Values.Select(argument => argument.Entity).Append(callInstance?.Entity).Append(_this));
        }

        return new CallBinding(state, bound, callInstance);
    }

    private CallInstance? InstanceFor(IMethodSymbol method, IOperation? instance, IOperation call, bool isLambdaOrLocalFunction)
    {
        if (isLambdaOrLocalFunction)
        {
            return new CallInstance(_this, _thisValue);
        }

        if (instance is not null)
        {
            PointsTo value = CachedValue(instance);
            return new CallInstance(EntityOrNull(instance), value.Kind == PointsToKind.Undefined ? PointsTo.Unknown : value);
        }

        return method.MethodKind == MethodKind.Constructor ? new CallInstance(null, CachedValue(call)) : null;
    }

    private void ApplyCallResult(OwnershipResult result, CallBinding binding, OwnershipFrame frame)
    {
        ApplyCalleeUnhandled(result);
        if (IsLambdaOrLocalFunction(frame.Owner))
        {
            foreach (KeyValuePair<FlowEntity, PointsTo> entry in result.Exit.Values.Where(entry => !IsOwnedBy(entry.Key, frame)))
            {
                _state.Values[entry.Key] = entry.Value;
            }
        }

        _state.Disposal.Clear();
        foreach (KeyValuePair<ObjectLocation, DisposeState> entry in result.Exit.Disposal)
        {
            _state.Disposal[entry.Key] = entry.Value;
        }

        WriteBackByRefArguments(result, binding);
        foreach (KeyValuePair<PointsTo, PointsTo> task in result.TaskResults)
        {
            SetTaskResult(task.Key, task.Value);
        }
    }

    private void WriteBackByRefArguments(OwnershipResult result, CallBinding binding)
    {
        foreach (KeyValuePair<IParameterSymbol, CallArgument> bound in binding.Arguments)
        {
            if (bound.Key.RefKind is RefKind.Ref or RefKind.Out && bound.Value.Entity is { } target
                && result.Exit.Values.TryGetValue(FlowEntity.ForVariable(bound.Key, bound.Key.Type, ParameterIdentity(bound.Key)), out PointsTo? written))
            {
                SetValue(target, written);
            }
        }
    }

    private void BindParameters()
    {
        foreach (IParameterSymbol parameter in _frame.Owner.Parameters)
        {
            FlowEntity entity = VariableEntity(parameter, parameter.Type);
            if (_frame.Arguments.TryGetValue(parameter.OriginalDefinition, out CallArgument? argument))
            {
                AssignToEntity(entity, argument.Operation, argument.Value);
                continue;
            }

            PointsTo onEntry = ShouldTrack(parameter.Type)
                ? PointsTo.To(ObjectLocation.OfSymbol(parameter, parameter.Type, _frame.CallStack), mayBeNull: true)
                : PointsTo.NoLocation;
            SetValue(entity, onEntry);
            _parametersOnEntry[parameter] = ValueOf(entity);
            if (!_frame.IsCalled && OwnsOnEntry(parameter))
            {
                foreach (ObjectLocation location in ValueOf(entity).Locations)
                {
                    SetDisposeState(location, DisposeState.NotDisposed);
                }
            }
        }
    }

    /// <summary>
    /// Returns whether the analyzed method owns what a parameter is given: a mark on the parameter decides; with none,
    /// CA2000's SetValueForParameterPointsToLocationOnEntry does.
    /// </summary>
    private bool OwnsOnEntry(IParameterSymbol parameter)
    {
        OwnershipMark mark = _types.MarkOf(parameter);
        if (mark != OwnershipMark.None)
        {
            return mark == OwnershipMark.Owned;
        }

        return _types.IsTransferType(parameter.Type) || (_run.Options.TransferAtConstructor && parameter.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.Constructor });
    }
}
