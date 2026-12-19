// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// How DN0109's flow analysis treats calls, as CA2000 does: Dispose, DisposeAsync and Close (not on the method's own
/// instance) dispose their instance; a static method whose name starts with "Create" or "Open" makes a new disposable;
/// a collection's Add takes what it adds; and a call to a non-virtual method, constructor, lambda or local function with a
/// body in this compilation is followed with its arguments. An argument to a call that is not followed passes ownership
/// only where the default (or a mark) says so. A native creation makes a new native value, and a call that closes, frees
/// or releases (by its name) releases the native values it is given.
/// </summary>
internal sealed partial class OwnershipAnalysis
{
    /// <inheritdoc />
    public override PointsTo VisitArgument(IArgumentOperation operation, object? argument)
    {
        PointsTo value = Visit(operation.Value, argument);
        _pendingArguments.Add(operation);
        _unfollowedArguments.Add(operation);
        return value;
    }

    /// <inheritdoc />
    public override PointsTo VisitInvocation(IInvocationOperation operation, object? argument)
    {
        PointsTo initial = DefaultVisit(operation, argument);
        IMethodSymbol method = operation.TargetMethod;
        if (method.MethodKind is MethodKind.LambdaMethod or MethodKind.LocalFunction or MethodKind.DelegateInvoke)
        {
            return InvokeLambdaOrDelegate(operation, initial);
        }

        PointsTo value = InvokeMethod(method, operation.Instance, operation.Arguments, operation);
        _values[operation] = value;
        value = AfterInvocation(operation, value);
        value = TakenFromTask(operation, value);
        value = AssignForInterlocked(operation) ?? value;
        AnalyzePredicate(operation);
        return value;
    }

    /// <inheritdoc />
    public override PointsTo VisitAwait(IAwaitOperation operation, object? argument) => ResultOfTask(operation.Operation, DefaultVisit(operation, argument));

    /// <inheritdoc />
    public override PointsTo VisitReturn(IReturnOperation operation, object? argument)
    {
        PointsTo value = Visit(operation.ReturnedValue, argument);
        ProcessReturnValue(operation.ReturnedValue);
        return value;
    }

    /// <inheritdoc />
    public override PointsTo VisitDynamicInvocation(IDynamicInvocationOperation operation, object? argument)
    {
        DefaultVisit(operation, argument);
        return ResultOf(operation, operation.Operation);
    }

    /// <inheritdoc />
    public override PointsTo VisitConversion(IConversionOperation operation, object? argument)
    {
        PointsTo operand = Visit(operation.Operand, argument);
        if (operation.OperatorMethod is not null)
        {
            EscapeThrough(operation, operation.Operand);
            return PointsTo.Unknown;
        }

        // A raw native value made from a number has no native call behind it: it is a new value, made by the conversion.
        if (NativeThings.IsRawValue(operation.Type) && !ShouldTrack(operation.Operand.Type))
        {
            return IsNativeZero(operation) ? PointsTo.NullLocation : PointsTo.To(ObjectLocation.Created(operation, operation.Type!, _frame.CallStack), mayBeNull: false);
        }

        PointsTo value = operation.Conversion.Exists ? operand : PointsTo.Unknown;
        return ConversionValue(operation, value);
    }

    private static bool IsCreateOrOpen(IMethodSymbol method) =>
        method.IsStatic
        && (method.Name.StartsWith("create", StringComparison.OrdinalIgnoreCase) || method.Name.StartsWith("open", StringComparison.OrdinalIgnoreCase));

    private static IParameterSymbol ParameterFor(IArgumentOperation argument, IMethodSymbol invoked, bool extensionWithReceiver)
    {
        if (argument.Parameter!.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.DelegateInvoke })
        {
            int ordinal = argument.Parameter.Ordinal + (extensionWithReceiver ? 1 : 0);
            return invoked.Parameters[ordinal].OriginalDefinition;
        }

        return argument.Parameter.OriginalDefinition;
    }

    private static bool IsTryGetOut(IArgumentOperation argument) =>
        argument.Parent is IInvocationOperation invocation
        && invocation.TargetMethod.ReturnType.SpecialType == SpecialType.System_Boolean
        && invocation.TargetMethod.Name.StartsWith("TryGet", StringComparison.Ordinal)
        && invocation.Arguments[invocation.Arguments.Length - 1] == argument;

    // A Denice Handle record is the native value it boxes (VisitObjectCreation), not a holder of it.
    private bool IsStoredByRecord(IArgumentOperation argument) =>
        argument.Parent is IObjectCreationOperation { Constructor.ContainingType.IsRecord: true } creation
        && !_types.Natives.IsValueBox(creation.Type)
        && argument.Parameter is { } parameter && StoredSlot.IsPrimaryConstructorParameter(parameter);

    private PointsTo InvokeMethod(IMethodSymbol method, IOperation? instance, ImmutableArray<IArgumentOperation> arguments, IOperation operation)
    {
        FollowCall(method, instance, arguments, operation, isLambdaOrLocalFunction: false);
        if (!arguments.IsEmpty && _types.IsCollectionAdd(method))
        {
            foreach (IArgumentOperation added in arguments)
            {
                EscapeThrough(added, added.Value);
            }
        }

        PointsTo value = ResultOf(operation, instance);
        if (IsSpecialNonNullResult(method) && !_calls.ContainsKey(operation))
        {
            value = value.MakeNonNull();
        }

        if (NativeThings.IsRelease(method))
        {
            MarkReleased(operation, instance, arguments);
        }

        return DisposeThrough(method, instance, operation, value);
    }

    private PointsTo DisposeThrough(IMethodSymbol method, IOperation? instance, IOperation operation, PointsTo value)
    {
        DisposeMethodKind kind = _types.DisposeMethodKindOf(method);
        if (kind is DisposeMethodKind.Dispose or DisposeMethodKind.DisposeBool or DisposeMethodKind.DisposeAsync
            || (kind == DisposeMethodKind.Close && instance?.Kind != OperationKind.InstanceReference))
        {
            MarkDisposed(operation, instance);
            return value;
        }

        if (kind != DisposeMethodKind.Close && (IsCreateOrOpen(method) || NativeThings.IsNativeCreation(operation, null, _frame.Owner)))
        {
            _values[operation] = value;
            StartTracking(operation, value);
            return value;
        }

        if (_exceptionPass && !IsPointsToPhase)
        {
            HandlePossibleThrowCore(operation);
        }

        return value;
    }

    private PointsTo ResultOf(IOperation operation, IOperation? instance)
    {
        if (!ShouldTrack(operation.Type))
        {
            return PointsTo.NoLocation;
        }

        if (_calls.TryGetValue(operation, out OwnershipResult? followed))
        {
            return followed.Returned ?? PointsTo.Unknown;
        }

        PointsTo made = PointsTo.To(ObjectLocation.Created(operation, operation.Type!, _frame.CallStack), mayBeNull: true);
        return ByInstance(instance, operation, made);
    }

    private PointsTo AfterInvocation(IInvocationOperation operation, PointsTo value)
    {
        IMethodSymbol method = operation.TargetMethod;
        if (operation.Arguments.Length == 1 && operation.Instance is not null && IsTaskConfigureAwait(method))
        {
            return CachedValue(operation.Instance);
        }

        if (operation.Arguments.Length == 1 && string.Equals(method.Name, "FromResult", StringComparison.Ordinal)
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, _types.Task))
        {
            SetTaskResult(value, CachedValue(operation.Arguments[0].Value));
        }

        if (operation.Arguments.Length == 2 && operation.Instance is null && IsAsyncDisposableConfigureAwait(method))
        {
            IArgumentOperation? first = operation.Arguments.FirstOrDefault(candidate => candidate.Parameter?.Ordinal == 0);
            return first is null ? value : CachedValue(first);
        }

        return value;
    }

    /// <summary>
    /// Returns the object a task's result is, where it is known, for an operation that takes the result out of the task;
    /// otherwise the operation's own value.
    /// </summary>
    private PointsTo ResultOfTask(IOperation task, PointsTo value) =>
        _taskResults.TryGetValue(CachedValue(task), out PointsTo? result) ? result : value;

    /// <summary>
    /// DN0109's departure from CA2000 (DisposeOwnedObjectsAnalyzer.md): <c>task.GetAwaiter().GetResult()</c> and a call to
    /// a method that takes a <c>Task&lt;T&gt;</c> and returns <c>T</c> (an <c>Await</c> helper) take the task's result out
    /// as <c>await</c> does, so whoever takes it owns the object, as if the task's method had returned it directly.
    /// CA2000 gives both a value of their own, so disposing it there does not dispose the object.
    /// </summary>
    private PointsTo TakenFromTask(IInvocationOperation operation, PointsTo value)
    {
        IMethodSymbol method = operation.TargetMethod;
        if (string.Equals(method.Name, "GetResult", StringComparison.Ordinal) && method.Parameters.IsEmpty
            && operation.Instance is IInvocationOperation { Instance: { } task } awaiter
            && string.Equals(awaiter.TargetMethod.Name, "GetAwaiter", StringComparison.Ordinal) && IsGenericTask(awaiter.TargetMethod.ContainingType))
        {
            return ResultOfTask(task, value);
        }

        IArgumentOperation? taken = operation.Arguments.FirstOrDefault(argument =>
            argument.Parameter?.Type is INamedTypeSymbol { TypeArguments.Length: 1 } parameterType && IsGenericTask(parameterType)
            && SymbolEqualityComparer.Default.Equals(parameterType.TypeArguments[0], method.ReturnType));
        return taken is null ? value : ResultOfTask(taken.Value, value);
    }

    private bool IsGenericTask(ITypeSymbol type) => SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, _types.GenericTask);

    private bool IsTaskConfigureAwait(IMethodSymbol method) =>
        string.Equals(method.Name, "ConfigureAwait", StringComparison.Ordinal) && method.Parameters.Length == 1
        && method.Parameters[0].Type.SpecialType == SpecialType.System_Boolean
        && SymbolEqualityComparer.Default.Equals(method.ContainingType.OriginalDefinition, _types.GenericTask);

    private bool IsAsyncDisposableConfigureAwait(IMethodSymbol method) =>
        method.IsExtensionMethod && string.Equals(method.Name, "ConfigureAwait", StringComparison.Ordinal) && method.Parameters.Length == 2
        && SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, _types.AsyncDisposable)
        && method.Parameters[1].Type.SpecialType == SpecialType.System_Boolean
        && _types.TaskAsyncEnumerableExtensions is { IsStatic: true } extensions
        && SymbolEqualityComparer.Default.Equals(method.ContainingType.OriginalDefinition, extensions);

    private bool IsSpecialNonNullResult(IMethodSymbol method) => IsSpecialFactory(method) || IsSpecialEmpty(method);

    private bool IsSpecialFactory(IMethodSymbol method)
    {
        if (!method.IsStatic || !method.Name.StartsWith("Create", StringComparison.Ordinal) || method.ReturnType.NullableAnnotation == NullableAnnotation.Annotated)
        {
            return false;
        }

        if (string.Equals(method.Name, "CreateInstance", StringComparison.Ordinal) && SymbolEqualityComparer.Default.Equals(method.ContainingType, _types.Activator))
        {
            return false;
        }

        return method.ContainingType.IsStatic || method.ContainingType.SpecialType != SpecialType.None
            || (method.ReturnType is INamedTypeSymbol returned && DerivesFromAnyConstructionOf(method.ContainingType, returned.OriginalDefinition));
    }

    /// <summary>
    /// Assigns what <c>Interlocked.Exchange</c> or <c>CompareExchange</c> stores, and returns what the call hands back
    /// when it is a raw native value: the value the location held before. Null otherwise.
    /// </summary>
    private PointsTo? AssignForInterlocked(IInvocationOperation operation)
    {
        IMethodSymbol method = operation.TargetMethod;
        if (_types.Interlocked is null || !SymbolEqualityComparer.Default.Equals(method.ContainingType.OriginalDefinition, _types.Interlocked)
            || method.Parameters.Length < 2 || method.Parameters[0].RefKind != RefKind.Ref
            || !SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, method.Parameters[1].Type))
        {
            return null;
        }

        bool exchange = string.Equals(method.Name, "Exchange", StringComparison.Ordinal) && method.Parameters.Length == 2 && method.Parameters[1].RefKind != RefKind.Ref;
        bool compareExchange = string.Equals(method.Name, "CompareExchange", StringComparison.Ordinal) && method.Parameters.Length == 3
            && method.Parameters[1].RefKind != RefKind.Ref && method.Parameters[2].RefKind != RefKind.Ref
            && SymbolEqualityComparer.Default.Equals(method.Parameters[1].Type, method.Parameters[2].Type);
        if (!exchange && !compareExchange)
        {
            return null;
        }

        IOperation target = operation.Arguments[0].Value;
        IOperation assigned = operation.Arguments[1].Value;
        PointsTo previous = CachedValue(target);
        AssignTo(target, assigned, CachedValue(assigned), mayBeAssignment: compareExchange);
        foreach (IArgumentOperation consumed in operation.Arguments)
        {
            _unfollowedArguments.Remove(consumed);
        }

        return NativeThings.IsRawValue(method.ReturnType) ? previous : null;
    }

    private PointsTo InvokeLambdaOrDelegate(IInvocationOperation operation, PointsTo initial)
    {
        List<CallTarget> targets = TargetsOf(operation);
        if (targets.Count == 0)
        {
            return initial;
        }

        OwnershipState saved = _state.Clone();
        OwnershipState? merged = null;
        PointsTo? value = null;
        foreach (CallTarget target in targets)
        {
            _state = saved.Clone();
            PointsTo result = InvokeTarget(target, operation);
            value = value is null ? result : PointsTo.Merge(value, result);
            merged = merged is null ? _state : Merge(merged, _state);
        }

        _state = merged!;
        return value!;
    }

    private PointsTo InvokeTarget(CallTarget target, IInvocationOperation operation)
    {
        if (target.Lambda is { } lambda)
        {
            FollowCall(lambda.Symbol, null, operation.Arguments, operation, isLambdaOrLocalFunction: true, lambda);
            return ResultOf(operation, null);
        }

        if (target.Method.MethodKind == MethodKind.LocalFunction)
        {
            FollowCall(target.Method, null, operation.Arguments, operation, isLambdaOrLocalFunction: true);
            return ResultOf(operation, null);
        }

        return InvokeMethod(target.Method, target.Instance, operation.Arguments, operation);
    }

    private List<CallTarget> TargetsOf(IInvocationOperation operation)
    {
        var targets = new List<CallTarget>();
        if (operation.TargetMethod.MethodKind == MethodKind.LocalFunction)
        {
            targets.Add(new CallTarget(operation.TargetMethod, null, null));
            return targets;
        }

        PointsTo target = operation.Instance is null ? PointsTo.Unknown : CachedValue(operation.Instance);
        if (target.Kind != PointsToKind.Known)
        {
            return targets;
        }

        foreach (ObjectLocation location in target.Locations)
        {
            if (CallTarget.Of(location.Creation) is not { } resolved)
            {
                return new List<CallTarget>();
            }

            targets.Add(resolved);
        }

        return targets;
    }

    private void PostProcessArgument(IArgumentOperation argument, bool unfollowed)
    {
        RefKind refKind = argument.Parameter?.RefKind ?? RefKind.None;
        bool byRef = refKind is RefKind.Ref or RefKind.Out;
        if (!unfollowed)
        {
            if (byRef && TryGetEntity(argument, out FlowEntity entity))
            {
                _values[argument] = ValueOf(entity);
                if (entity.Symbol is IFieldSymbol)
                {
                    EscapeThrough(argument, argument);
                }
            }

            // [Owned] hands the object to the followed callee whatever its body does with it.
            if (MarkAt(argument) == OwnershipMark.Owned)
            {
                ApplyEscape(argument, CachedValue(argument.Value).Locations);
            }
        }
        else
        {
            if (byRef)
            {
                ProcessByRefArgument(argument, refKind);
            }

            // A positional record's constructor stores each argument in its property: a native value passed there is kept
            // by the record.
            if (PassesOwnership(argument) || (IsStoredByRecord(argument) && _types.IsReleasedNative(argument.Value.Type)))
            {
                ApplyEscape(argument, CachedValue(argument.Value).Locations);
            }
            else if (_condition == ControlFlowConditionKind.WhenFalse && refKind == RefKind.Out
                && argument.Parent is IInvocationOperation { TargetMethod.ReturnType.SpecialType: SpecialType.System_Boolean })
            {
                Invalidate(argument);
            }
        }

        if (MarkAt(argument) == OwnershipMark.Owned)
        {
            RecordBorrowedDisposal(argument, CachedValue(argument.Value));
        }

        if (byRef)
        {
            ApplyRecordedEscapes(argument);
        }
    }

    private void ProcessByRefArgument(IArgumentOperation argument, RefKind refKind)
    {
        PointsTo value = PointsTo.Unknown;
        if (TryGetEntity(argument, out FlowEntity entity))
        {
            PointsTo made = TracksEntity(entity)
                ? PointsTo.To(ObjectLocation.Created(argument, entity.Type, _frame.CallStack), mayBeNull: true)
                : ValueOf(entity);
            AssignToEntity(entity, argument, made);
            value = ValueOf(entity);
        }

        if (refKind == RefKind.Ref)
        {
            value = PointsTo.Merge(value, CachedValue(argument.Value));
        }

        if (_pointsTo is null || !_pointsTo.Values.TryGetValue(argument, out PointsTo? frozen))
        {
            frozen = value;
        }

        _values[argument] = frozen;
        AssignTo(argument.Value, argument, frozen);
        if (refKind == RefKind.Ref)
        {
            EscapeThrough(argument, argument.Value);
        }

        if (argument.Value is IMemberReferenceOperation || argument.Value.Kind == OperationKind.ArrayElementReference)
        {
            EscapeThrough(argument, argument);
        }

        if (!IsTryGetOut(argument) && argument.Value.Type is not null)
        {
            StartTracking(argument.Value, frozen);
            if (refKind == RefKind.Ref)
            {
                foreach (ObjectLocation location in frozen.Locations)
                {
                    SetDisposeState(location, DisposeState.Unknown);
                }
            }
        }
    }

    /// <summary>
    /// Returns the mark on the parameter an argument is passed to. A mark on an <c>out</c> parameter is not read: what
    /// comes back through it is always the caller's.
    /// </summary>
    private OwnershipMark MarkAt(IArgumentOperation argument) =>
        argument.Parameter is { RefKind: not RefKind.Out } parameter ? _types.MarkOf(parameter.OriginalDefinition) : OwnershipMark.None;

    /// <summary>
    /// Returns whether passing an argument to a call that is not followed hands the object to the callee: a mark on the
    /// parameter decides; with none, CA2000's IsDisposeOwnershipTransfer does.
    /// </summary>
    private bool PassesOwnership(IArgumentOperation argument)
    {
        if (argument.Parameter is not { } parameter || parameter.RefKind == RefKind.Out)
        {
            return false;
        }

        OwnershipMark mark = MarkAt(argument);
        if (mark != OwnershipMark.None)
        {
            return mark == OwnershipMark.Owned;
        }

        return argument.Parent switch
        {
            IObjectCreationOperation => _run.Options.TransferAtConstructor || _types.IsTransferType(parameter.Type),
            IInvocationOperation invocation => _run.Options.TransferAtMethodCall || (IsCreateOrOpen(invocation.TargetMethod) && _types.IsTransferType(parameter.Type)),
            _ => false,
        };
    }
}
