// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// How DN0109's flow analysis changes the dispose state of objects, as CA2000's dispose analysis does: a disposable
/// creation starts "not disposed", a dispose call disposes, an escape marks "escaped", and a null check marks the objects
/// it rules out on a branch. A native creation starts a native value "not disposed" as well, and a call that closes,
/// frees or releases it disposes it.
/// </summary>
internal sealed partial class OwnershipAnalysis
{
    /// <inheritdoc />
    public override PointsTo VisitObjectCreation(IObjectCreationOperation operation, object? argument)
    {
        PointsTo value = StartCreation(operation);
        DefaultVisit(operation, argument);
        if (operation.Constructor is { } constructor)
        {
            FollowCall(constructor, null, operation.Arguments, operation, isLambdaOrLocalFunction: false);
        }

        // A Lazy<T> of a native value is what its factory makes: the factory is followed as if called here.
        if (_types.Natives.IsLazyNative(operation.Type)
            && operation.Arguments.Select(factory => factory.Value).OfType<IDelegateCreationOperation>().FirstOrDefault()?.Target is IFlowAnonymousFunctionOperation factoryLambda)
        {
            FollowCall(factoryLambda.Symbol, null, ImmutableArray<IArgumentOperation>.Empty, operation, isLambdaOrLocalFunction: true, factoryLambda);
            return ResultOf(operation, null);
        }

        // A Denice Handle record made from a native value is that native value.
        if (_types.Natives.IsValueBox(operation.Type)
            && operation.Arguments.FirstOrDefault(boxed => NativeThings.IsRawValue(boxed.Value.Type)) is { } boxedValue)
        {
            return CachedValue(boxedValue.Value);
        }

        StartTracking(operation, value);
        return value;
    }

    /// <inheritdoc />
    public override PointsTo VisitFunctionPointerInvocation(IFunctionPointerInvocationOperation operation, object? argument)
    {
        DefaultVisit(operation, argument);
        PointsTo value = ResultOf(operation, null);
        _values[operation] = value;
        StartTracking(operation, value);
        return value;
    }

    /// <inheritdoc />
    public override PointsTo VisitTypeParameterObjectCreation(ITypeParameterObjectCreationOperation operation, object? argument)
    {
        PointsTo value = StartCreation(operation);
        DefaultVisit(operation, argument);
        StartTracking(operation, value);
        return value;
    }

    /// <inheritdoc />
    public override PointsTo VisitDynamicObjectCreation(IDynamicObjectCreationOperation operation, object? argument)
    {
        PointsTo value = StartCreation(operation);
        DefaultVisit(operation, argument);
        StartTracking(operation, value);
        return value;
    }

    /// <inheritdoc />
    public override PointsTo VisitAnonymousObjectCreation(IAnonymousObjectCreationOperation operation, object? argument)
    {
        PointsTo value = StartCreation(operation);
        bool saved = _insideAnonymousObject;
        _insideAnonymousObject = true;
        DefaultVisit(operation, argument);
        _insideAnonymousObject = saved;
        return value;
    }

    /// <inheritdoc />
    public override PointsTo VisitArrayCreation(IArrayCreationOperation operation, object? argument)
    {
        PointsTo value = StartCreation(operation);
        foreach (IOperation size in operation.DimensionSizes)
        {
            Visit(size, argument);
        }

        Visit(operation.Initializer, argument);
        return value;
    }

    /// <inheritdoc />
    public override PointsTo VisitCollectionExpression(ICollectionExpressionOperation operation, object? argument)
    {
        PointsTo value = StartCreation(operation);
        DefaultVisit(operation, argument);
        return value;
    }

    /// <inheritdoc />
    public override PointsTo VisitArrayInitializer(IArrayInitializerOperation operation, object? argument)
    {
        IArrayCreationOperation? creation = AncestorOf<IArrayCreationOperation>(operation);
        foreach (IOperation element in operation.ElementValues)
        {
            Visit(element, argument);
            if (creation is not null)
            {
                EscapeThrough(element, element);
            }
        }

        return creation is null ? PointsTo.Unknown : CachedValue(creation);
    }

    /// <inheritdoc />
    public override PointsTo VisitDelegateCreation(IDelegateCreationOperation operation, object? argument)
    {
        DefaultVisit(operation, argument);
        return operation.Type is null ? PointsTo.Unknown : PointsTo.To(ObjectLocation.Created(operation, operation.Type, _frame.CallStack), mayBeNull: false);
    }

    /// <inheritdoc />
    public override PointsTo VisitFlowAnonymousFunction(IFlowAnonymousFunctionOperation operation, object? argument)
    {
        _run.RecordLambda(operation, _frame.Graph);
        return ValueOfLiteral(operation);
    }

    /// <inheritdoc />
    public override PointsTo VisitIsNull(IIsNullOperation operation, object? argument)
    {
        DefaultVisit(operation, argument);
        AnalyzePredicate(operation);
        if (_condition == Microsoft.CodeAnalysis.FlowAnalysis.ControlFlowConditionKind.WhenTrue)
        {
            Invalidate(operation.Operand);
        }

        return PointsTo.NoLocation;
    }

    /// <inheritdoc />
    public override PointsTo VisitBinaryOperator(IBinaryOperation operation, object? argument)
    {
        PointsTo left = Visit(operation.LeftOperand, argument);
        PointsTo right = Visit(operation.RightOperand, argument);
        InvalidateOnNullComparison(operation);
        if (IsComparison(operation))
        {
            AnalyzePredicate(operation);
        }

        // Arithmetic on a raw native value (a pointer plus an offset) still names the native thing it started from.
        if (NativeThings.IsRawValue(operation.Type))
        {
            return (NativeThings.IsRawValue(operation.LeftOperand.Type), NativeThings.IsRawValue(operation.RightOperand.Type)) switch
            {
                (true, true) => PointsTo.Merge(left, right),
                (true, false) => left,
                (false, true) => right,
                _ => PointsTo.Unknown,
            };
        }

        return PointsTo.Unknown;
    }

    /// <inheritdoc />
    public override PointsTo VisitUnaryOperator(IUnaryOperation operation, object? argument)
    {
        PointsTo value = Visit(operation.Operand, argument);
        if (operation.OperatorKind == UnaryOperatorKind.Not)
        {
            AnalyzePredicate(operation);
        }

        return value;
    }

    private static T? AncestorOf<T>(IOperation operation)
        where T : class, IOperation
    {
        for (IOperation? current = operation.Parent; current is not null; current = current.Parent)
        {
            if (current is T found)
            {
                return found;
            }
        }

        return null;
    }

    private static bool IsComparison(IBinaryOperation operation) => operation.OperatorKind is
        BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals or BinaryOperatorKind.ObjectValueEquals or BinaryOperatorKind.ObjectValueNotEquals
        or BinaryOperatorKind.LessThan or BinaryOperatorKind.LessThanOrEqual or BinaryOperatorKind.GreaterThan or BinaryOperatorKind.GreaterThanOrEqual;

    private PointsTo StartCreation(IOperation creation)
    {
        PointsTo value = creation.Type is null ? PointsTo.Unknown : PointsTo.To(ObjectLocation.Created(creation, creation.Type, _frame.CallStack), mayBeNull: false);
        _values[creation] = value;
        return value;
    }

    private void StartTracking(IOperation creation, PointsTo value)
    {
        if (_exceptionPass && !IsPointsToPhase)
        {
            HandlePossibleThrowCore(creation);
        }

        ITypeSymbol? type = creation.Type;
        bool owned = _types.IsDisposable(type) ? !_types.NeedsNoDispose(type!) : _types.Natives.IsNativeValue(type) && IsNativeCreation(creation);
        if (!owned || !_blockReachable)
        {
            return;
        }

        foreach (ObjectLocation location in value.Locations)
        {
            SetDisposeState(location, DisposeState.NotDisposed);
        }
    }

    /// <summary>
    /// In the dispose phase, starts tracking the object a tracked instance field held on entry, at the field's first
    /// reference on each path, as CA2213's analysis of a Dispose method does.
    /// </summary>
    private void TrackFieldOnEntry(IOperation operation, PointsTo value)
    {
        if (IsPointsToPhase || TrackedFieldOf(operation) is not { } field || value.Kind != PointsToKind.Known || value.Locations.Count != 1)
        {
            return;
        }

        ObjectLocation location = value.Locations.Single();
        if (location.Kind != ObjectLocationKind.Member)
        {
            return;
        }

        if (_run.FieldLocations.ContainsKey(field))
        {
            if (!_state.Disposal.ContainsKey(location))
            {
                StartTracking(operation, value);
            }

            return;
        }

        StartTracking(operation, value);
        if (_state.Disposal.TryGetValue(location, out DisposeState? state) && state.Kind == DisposeKind.NotDisposed)
        {
            _run.RecordFieldLocation(field, location);
        }
    }

    // The tracked instance field of the analyzed object a reference reads: a field, or the backing field of an
    // auto-property (a native field is often an auto-property), read on this object.
    private IFieldSymbol? TrackedFieldOf(IOperation reference)
    {
        IFieldSymbol? field = reference switch
        {
            IFieldReferenceOperation { Field.IsStatic: false, Instance.Kind: OperationKind.InstanceReference } read => read.Field,
            IPropertyReferenceOperation { Arguments.IsEmpty: true, Property.IsStatic: false, Instance.Kind: OperationKind.InstanceReference } read => TypeFacts.BackingFieldOf(read.Property),
            _ => null,
        };
        return field is not null && _run.TrackedFields.Contains(field) ? field : null;
    }

    private void SetDisposeState(ObjectLocation location, DisposeState state)
    {
        if (!location.IsNull && location.Type is { } type
            && (((!type.IsValueType || type.IsRefLikeType) && _types.IsDisposable(type)) || _types.IsReleasedNative(type)))
        {
            _state.Disposal[location] = state;
        }
    }

    /// <summary>
    /// Returns whether an operation makes a native value its method owns: a native creation's result or <c>out</c>
    /// argument (<see cref="NativeThings.IsNativeCreation"/>), or, in a Dispose method, a tracked field's value on entry.
    /// </summary>
    private bool IsNativeCreation(IOperation creation)
    {
        if (creation is IFieldReferenceOperation or IPropertyReferenceOperation)
        {
            return TrackedFieldOf(creation) is not null;
        }

        return creation.Parent is IArgumentOperation { Parameter.RefKind: RefKind.Out or RefKind.Ref, Parent: { } call } argument
            ? NativeThings.IsNativeCreation(call, argument.Parameter, _frame.Owner)
            : NativeThings.IsNativeCreation(creation, null, _frame.Owner);
    }

    private void MarkDisposed(IOperation disposing, IOperation? instance)
    {
        if (instance is null || !_types.IsDisposable(instance.Type))
        {
            return;
        }

        RecordBorrowedDisposal(disposing, CachedValue(instance));
        MarkLocationsDisposed(disposing, CachedValue(instance), _types.IsDisposable);
    }

    /// <summary>A call that closes, frees or releases (<see cref="NativeThings.IsRelease"/>) the native values it is
    /// given, or is made on, releases them.</summary>
    private void MarkReleased(IOperation release, IOperation? instance, IEnumerable<IArgumentOperation> arguments)
    {
        foreach (IOperation released in arguments.Select(given => given.Value).Append(instance).OfType<IOperation>().Where(given => _types.IsReleasedNative(given.Type)))
        {
            RecordBorrowedDisposal(release, CachedValue(released));
            MarkLocationsDisposed(release, CachedValue(released), _types.IsReleasedNative);
        }
    }

    private void MarkLocationsDisposed(IOperation disposing, PointsTo value, System.Func<ITypeSymbol?, bool> applies)
    {
        foreach (ObjectLocation location in value.Locations.Where(location => applies(location.Type)))
        {
            if (_state.Disposal.TryGetValue(location, out DisposeState? current))
            {
                SetDisposeState(location, current.WithDisposing(disposing));
            }
        }
    }

    /// <summary>
    /// Records, in the dispose phase, that an operation disposes a <c>[Borrowed]</c> parameter of the analyzed method or
    /// hands it to an <c>[Owned]</c> parameter: the method does not own it. Inside a followed call, the call in the
    /// analyzed method is recorded.
    /// </summary>
    private void RecordBorrowedDisposal(IOperation operation, PointsTo value)
    {
        if (IsPointsToPhase)
        {
            return;
        }

        foreach (ObjectLocation location in value.Locations.Where(location => location.CallStack.IsEmpty))
        {
            if (location.Symbol is IParameterSymbol parameter && _types.MarkOf(parameter) == OwnershipMark.Borrowed)
            {
                _run.RecordBorrowedDisposal(_frame.CallStack.IsEmpty ? operation : _frame.CallStack.Peek(), parameter);
            }
        }
    }

    private void Invalidate(IOperation instance)
    {
        foreach (ObjectLocation location in CachedValue(instance).Locations)
        {
            if (_state.Disposal.TryGetValue(location, out DisposeState? current) && current.Kind != DisposeKind.NotDisposable)
            {
                SetDisposeState(location, DisposeState.Invalid);
            }
        }
    }

    private void InvalidateOnNullComparison(IBinaryOperation operation)
    {
        bool equalsOnTrue = _condition == Microsoft.CodeAnalysis.FlowAnalysis.ControlFlowConditionKind.WhenTrue
            && operation.OperatorKind is BinaryOperatorKind.Equals or BinaryOperatorKind.ObjectValueEquals;
        bool notEqualsOnFalse = _condition == Microsoft.CodeAnalysis.FlowAnalysis.ControlFlowConditionKind.WhenFalse
            && operation.OperatorKind is BinaryOperatorKind.NotEquals or BinaryOperatorKind.ObjectValueNotEquals;
        if (!equalsOnTrue && !notEqualsOnFalse)
        {
            return;
        }

        if (CachedValue(operation.RightOperand).NullState == NullState.Null)
        {
            Invalidate(operation.LeftOperand);
        }
        else if (CachedValue(operation.LeftOperand).NullState == NullState.Null)
        {
            Invalidate(operation.RightOperand);
        }
    }

    /// <summary>
    /// Records, in the points-to phase, that an operation carries the objects another operation may be out of the method;
    /// the dispose phase marks them escaped when it visits the escaping operation. A later record for the same operation
    /// replaces an earlier one, as in CA2000.
    /// </summary>
    private void EscapeThrough(IOperation escaping, IOperation escaped, Dictionary<IOperation, HashSet<ObjectLocation>>? records = null)
    {
        if (!IsPointsToPhase)
        {
            return;
        }

        PointsTo value = CachedValue(escaped);
        if (value.Kind == PointsToKind.Captures)
        {
            foreach (IOperation captured in value.Captures)
            {
                EscapeThrough(escaping, captured, records);
            }

            return;
        }

        FlowEntity? entity = TryGetEntity(escaped, out FlowEntity found) ? found : null;
        (records ?? _escapes)[escaping] = EscapedLocationsOf(value, entity);
    }

    private void ApplyRecordedEscapes(IOperation operation)
    {
        if (_pointsTo is null)
        {
            return;
        }

        if (_pointsTo.Escapes.TryGetValue(operation, out HashSet<ObjectLocation>? escaped))
        {
            ApplyEscape(operation, escaped);
        }

        if (_pointsTo.ReturnEscapes.TryGetValue(operation, out HashSet<ObjectLocation>? returned))
        {
            ApplyEscape(operation, returned);
        }
    }

    private HashSet<ObjectLocation> EscapedLocationsOf(PointsTo value, FlowEntity? entity)
    {
        var locations = new HashSet<ObjectLocation>();
        AddEscapedLocations(value, locations, new HashSet<PointsTo>());
        if (entity is not null && TypeFacts.HasValueCopySemantics(entity.Type))
        {
            AddEscapedLocations(entity.InstanceLocation, locations, new HashSet<PointsTo>());
        }

        return locations;
    }

    private void AddEscapedLocations(PointsTo value, HashSet<ObjectLocation> locations, HashSet<PointsTo> seen)
    {
        if (value.Locations.IsEmpty || value.Equals(PointsTo.NoLocation) || value.Equals(PointsTo.NullLocation) || !seen.Add(value))
        {
            return;
        }

        locations.UnionWith(value.Locations.Where(CanEscape));
        foreach (FlowEntity child in ChildrenOf(value))
        {
            locations.UnionWith(ValueOf(child).Locations.Where(CanEscape));
        }

        if ((_pointsTo?.TaskResults ?? _taskResults).TryGetValue(value, out PointsTo? wrapped))
        {
            AddEscapedLocations(wrapped, locations, seen);
        }
    }

    /// <summary>
    /// Returns whether an object can be carried out of the method: one created here (CA2000), or what an <c>[Owned]</c>
    /// parameter was given, which this method owns.
    /// </summary>
    private bool CanEscape(ObjectLocation location) =>
        location.Creation is not null || (location.Symbol is IParameterSymbol parameter && _types.MarkOf(parameter) == OwnershipMark.Owned);

    private void ApplyEscape(IOperation escaping, IEnumerable<ObjectLocation> locations)
    {
        foreach (ObjectLocation location in locations)
        {
            if (_state.Disposal.TryGetValue(location, out DisposeState? current) && current.Kind != DisposeKind.Unknown)
            {
                SetDisposeState(location, DisposeState.EscapedBy(escaping));
            }
        }
    }
}
