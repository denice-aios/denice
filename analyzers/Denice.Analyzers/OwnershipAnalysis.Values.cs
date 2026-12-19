// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// The objects DN0109's flow analysis takes each reading operation to be, and how assignments, flow captures, tuples,
/// conversions and patterns move them, as CA2000's points-to analysis moves them. Storing a value in a field, property or
/// array element carries the object out of the method. A zero native value is null, and a Denice Handle record's
/// <c>Value</c> is the box itself.
/// </summary>
internal sealed partial class OwnershipAnalysis
{
    private readonly Dictionary<ITupleOperation, ImmutableArray<FlowEntity>> _tupleElements = new();

    /// <inheritdoc />
    public override PointsTo VisitLocalReference(ILocalReferenceOperation operation, object? argument) => ReferenceValue(operation, ValueOfLiteral(operation));

    /// <inheritdoc />
    public override PointsTo VisitParameterReference(IParameterReferenceOperation operation, object? argument) => ReferenceValue(operation, ValueOfLiteral(operation));

    /// <inheritdoc />
    public override PointsTo VisitFieldReference(IFieldReferenceOperation operation, object? argument)
    {
        if (IsNativeZero(operation.Field))
        {
            DefaultVisit(operation, argument);
            return PointsTo.NullLocation;
        }

        PointsTo value = ReferenceValue(operation, DefaultVisit(operation, argument));
        TrackFieldOnEntry(operation, value);
        if (IsSpecialEmpty(operation.Field) && value.NullState != NullState.Null)
        {
            return value.MakeNonNull();
        }

        return ByInstance(operation.Instance, operation, value);
    }

    /// <inheritdoc />
    public override PointsTo VisitPropertyReference(IPropertyReferenceOperation operation, object? argument)
    {
        PointsTo value = ReferenceValue(operation, DefaultVisit(operation, argument));
        TrackFieldOnEntry(operation, value);

        // DN0109's departure from CA2000: task.Result takes the task's result out as await does.
        if (operation.Instance is { } task && string.Equals(operation.Property.Name, "Result", StringComparison.Ordinal)
            && IsGenericTask(operation.Property.ContainingType))
        {
            return ResultOfTask(task, value);
        }

        if (IsSpecialEmpty(operation.Property) && value.NullState != NullState.Null)
        {
            return value.MakeNonNull();
        }

        // A Denice Handle record, or a Lazy<T> of a native value, and the native value it boxes are one native thing: its
        // Value is the box itself.
        if (operation.Instance is { } box && (_types.Natives.IsValueBox(box.Type) || _types.Natives.IsLazyNative(box.Type))
            && (NativeThings.IsRawValue(operation.Type) || operation.Type is ITypeParameterSymbol)
            && string.Equals(operation.Property.Name, "Value", StringComparison.Ordinal))
        {
            return CachedValue(box);
        }

        return ByInstance(operation.Instance, operation, value);
    }

    /// <inheritdoc />
    public override PointsTo VisitEventReference(IEventReferenceOperation operation, object? argument) =>
        ByInstance(operation.Instance, operation, ReferenceValue(operation, DefaultVisit(operation, argument)));

    /// <inheritdoc />
    public override PointsTo VisitMethodReference(IMethodReferenceOperation operation, object? argument) =>
        ByInstance(operation.Instance, operation, ReferenceValue(operation, DefaultVisit(operation, argument)));

    /// <inheritdoc />
    public override PointsTo VisitArrayElementReference(IArrayElementReferenceOperation operation, object? argument) =>
        ByInstance(operation.ArrayReference, operation, ReferenceValue(operation, DefaultVisit(operation, argument)));

    /// <inheritdoc />
    public override PointsTo VisitDynamicMemberReference(IDynamicMemberReferenceOperation operation, object? argument) =>
        ByInstance(operation.Instance, operation, ReferenceValue(operation, DefaultVisit(operation, argument)));

    /// <inheritdoc />
    public override PointsTo VisitDynamicIndexerAccess(IDynamicIndexerAccessOperation operation, object? argument) =>
        ByInstance(operation.Operation, operation, DefaultVisit(operation, argument));

    /// <inheritdoc />
    public override PointsTo VisitInstanceReference(IInstanceReferenceOperation operation, object? argument) =>
        _insideAnonymousObject && operation.ReferenceKind == InstanceReferenceKind.ImplicitReceiver ? PointsTo.Unknown : _thisValue;

    /// <inheritdoc />
    public override PointsTo VisitFlowCapture(IFlowCaptureOperation operation, object? argument)
    {
        PointsTo value = Visit(operation.Value, argument);
        FlowEntity entity = CaptureEntity(operation.Id, operation.Value.Type);
        if (_lvalueCaptures.Contains(operation.Id))
        {
            PointsTo captured = PointsTo.ToCapture(operation.Value);
            SetValue(entity, captured);
            return captured;
        }

        AssignTo(operation, operation.Value, value);
        RecordCaptureCopy(operation, entity);
        return value;
    }

    /// <inheritdoc />
    public override PointsTo VisitFlowCaptureReference(IFlowCaptureReferenceOperation operation, object? argument)
    {
        FlowEntity entity = CaptureEntity(operation.Id, operation.Type);
        if (IsLValueReference(operation))
        {
            return ValueOf(entity);
        }

        if (_lvalueCaptures.Contains(operation.Id))
        {
            IFlowCaptureOperation? capture = _frame.Graph.Blocks.SelectMany(block => block.Operations)
                .SelectMany(statement => statement.DescendantsAndSelf())
                .OfType<IFlowCaptureOperation>()
                .FirstOrDefault(candidate => candidate.Id.Equals(operation.Id));
            return capture is null ? PointsTo.Unknown : CachedValue(capture.Value);
        }

        return ShouldTrack(operation.Type) ? ValueOf(entity) : ValueOfLiteral(operation);
    }

    /// <inheritdoc />
    public override PointsTo VisitSimpleAssignment(ISimpleAssignmentOperation operation, object? argument) => VisitAssignment(operation, argument);

    /// <inheritdoc />
    public override PointsTo VisitDeconstructionAssignment(IDeconstructionAssignmentOperation operation, object? argument)
    {
        PointsTo value = VisitAssignment(operation, argument);
        Deconstruct(operation.Target, ChildrenOf(CachedValue(operation.Value)).ToArray());
        return value;
    }

    /// <inheritdoc />
    public override PointsTo VisitCompoundAssignment(ICompoundAssignmentOperation operation, object? argument)
    {
        PointsTo target = Visit(operation.Target, argument);
        Visit(operation.Value, argument);
        PointsTo value = target.Kind == PointsToKind.Captures ? target : PointsTo.Unknown;
        AssignToTargetOf(operation.Target, operation.Value, value);
        return value;
    }

    /// <inheritdoc />
    public override PointsTo VisitIncrementOrDecrement(IIncrementOrDecrementOperation operation, object? argument)
    {
        Visit(operation.Target, argument);
        AssignTo(operation.Target, null, PointsTo.Unknown);
        return PointsTo.Unknown;
    }

    /// <inheritdoc />
    public override PointsTo VisitDefaultValue(IDefaultValueOperation operation, object? argument) => DefaultOfType(operation.Type);

    /// <inheritdoc />
    public override PointsTo VisitParenthesized(IParenthesizedOperation operation, object? argument) => Visit(operation.Operand, argument);

    /// <inheritdoc />
    public override PointsTo VisitDeclarationExpression(IDeclarationExpressionOperation operation, object? argument) => Visit(operation.Expression, argument);

    /// <inheritdoc />
    public override PointsTo VisitConstantPattern(IConstantPatternOperation operation, object? argument) => Visit(operation.Value, argument);

    /// <inheritdoc />
    public override PointsTo VisitTranslatedQuery(ITranslatedQueryOperation operation, object? argument) => Visit(operation.Operation, argument);

    /// <inheritdoc />
    public override PointsTo VisitIsType(IIsTypeOperation operation, object? argument)
    {
        DefaultVisit(operation, argument);
        return PointsTo.NoLocation;
    }

    /// <inheritdoc />
    public override PointsTo VisitInterpolatedString(IInterpolatedStringOperation operation, object? argument)
    {
        DefaultVisit(operation, argument);
        return PointsTo.NoLocation;
    }

    /// <inheritdoc />
    public override PointsTo VisitSizeOf(ISizeOfOperation operation, object? argument) => PointsTo.NoLocation;

    /// <inheritdoc />
    public override PointsTo VisitTypeOf(ITypeOfOperation operation, object? argument) => PointsTo.NoLocation;

    /// <inheritdoc />
    public override PointsTo VisitCaughtException(ICaughtExceptionOperation operation, object? argument)
    {
        if (operation.Type is not null)
        {
            MergeUnhandled(operation.Type);
        }

        return PointsTo.UnknownNotNull;
    }

    /// <inheritdoc />
    public override PointsTo VisitTuple(ITupleOperation operation, object? argument)
    {
        ITypeSymbol? type = operation.Type is INamedTypeSymbol named ? named.TupleUnderlyingType ?? named : null;
        PointsTo value = type is null ? PointsTo.Unknown : PointsTo.To(ObjectLocation.Created(operation, type, _frame.CallStack), mayBeNull: false);
        _values[operation] = value;
        PointsTo[] elements = operation.Elements.Select(element => Visit(element, argument)).ToArray();
        if (IsDeconstructionTarget(operation))
        {
            return value;
        }

        ImmutableArray<FlowEntity> entities = TupleElementEntities(operation);
        for (int index = 0; index < operation.Elements.Length; index++)
        {
            if (entities.IsEmpty)
            {
                AssignTo(operation.Elements[index], operation, PointsTo.Unknown);
            }
            else if (entities[index].Type.IsTupleType)
            {
                SetValue(entities[index], elements[index]);
            }
            else
            {
                AssignToEntity(entities[index], operation.Elements[index], elements[index]);
            }
        }

        return value;
    }

    /// <inheritdoc />
    public override PointsTo VisitIsPattern(IIsPatternOperation operation, object? argument)
    {
        PointsTo operand = Visit(operation.Value, argument);
        Visit(operation.Pattern, argument);
        PointsTo patternValue = AssignedValueForPattern(operation, operand);

        // `x is { } y` and `x is not { } y` bind y to x as `x is T y` does.
        IPatternOperation declaring = operation.Pattern is INegatedPatternOperation negated ? negated.Pattern : operation.Pattern;
        if (declaring is IDeclarationPatternOperation or IRecursivePatternOperation { DeclaredSymbol: ILocalSymbol })
        {
            AssignTo(declaring, operation.Value, patternValue);
        }

        AnalyzePredicate(operation);
        return PointsTo.Unknown;
    }

    // IntPtr.Zero and UIntPtr.Zero name no native thing, as null names no object.
    private static bool IsNativeZero(IFieldSymbol field) =>
        field.IsStatic && field.ContainingType.SpecialType is SpecialType.System_IntPtr or SpecialType.System_UIntPtr
        && string.Equals(field.Name, "Zero", StringComparison.Ordinal);

    private static bool IsSpecialEmpty(ISymbol symbol) =>
        symbol.IsStatic
        && string.Equals(symbol.Name, "Empty", StringComparison.Ordinal)
        && (symbol is IFieldSymbol { IsReadOnly: true } or IPropertySymbol { IsReadOnly: true } || symbol.Kind == SymbolKind.Method)
        && (symbol.ContainingType.SpecialType != SpecialType.None
            || (MemberTypeOf(symbol) is INamedTypeSymbol type && DerivesFromAnyConstructionOf(symbol.ContainingType, type.OriginalDefinition)));

    private static ITypeSymbol? MemberTypeOf(ISymbol symbol) => symbol switch
    {
        IFieldSymbol field => field.Type,
        IPropertySymbol property => property.Type,
        IMethodSymbol method => method.ReturnType,
        _ => null,
    };

    private static bool DerivesFromAnyConstructionOf(ITypeSymbol type, INamedTypeSymbol definition)
    {
        if (definition.TypeKind == TypeKind.Interface && type.AllInterfaces.Any(implemented => SymbolEqualityComparer.Default.Equals(implemented.OriginalDefinition, definition)))
        {
            return true;
        }

        for (ITypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, definition))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDeconstructionTarget(ITupleOperation operation)
    {
        for (IOperation? current = operation.Parent; current is not null; current = current.Parent)
        {
            if (current is IDeconstructionAssignmentOperation deconstruction)
            {
                return deconstruction.Target.DescendantsAndSelf().Contains(operation);
            }
        }

        return false;
    }

    private static bool IsMatchingElement(FlowEntity? element, FlowEntity? assigned)
    {
        if (element is null || assigned is null)
        {
            return false;
        }

        if (element.Parent is null)
        {
            return assigned.Parent is null && SymbolEqualityComparer.Default.Equals(element.Type.OriginalDefinition, assigned.Type.OriginalDefinition);
        }

        return element.Symbol is IFieldSymbol elementField && assigned.Symbol is IFieldSymbol assignedField
            && SymbolEqualityComparer.Default.Equals(elementField.OriginalDefinition, assignedField.OriginalDefinition)
            && IsMatchingElement(element.Parent, assigned.Parent);
    }

    private static ITupleOperation? ParentTupleOf(ITupleOperation operation, out IOperation? element)
    {
        IOperation previous = operation;
        for (IOperation? current = operation.Parent; current is not null; current = current.Parent)
        {
            if (current is ITupleOperation parent)
            {
                element = previous;
                return parent;
            }

            if (current.Kind is not (OperationKind.Parenthesized or OperationKind.Conversion or OperationKind.DeclarationExpression))
            {
                break;
            }

            previous = current;
        }

        element = null;
        return null;
    }

    private PointsTo ReferenceValue(IOperation operation, PointsTo fallback) =>
        ShouldTrack(operation.Type) && TryGetEntity(operation, out FlowEntity entity) ? ValueOf(entity) : fallback;

    private PointsTo ByInstance(IOperation? instance, IOperation operation, PointsTo value)
    {
        if (TypeFacts.IsNonNullableValueType(operation.Type))
        {
            return value.MakeNonNull();
        }

        NullState instanceState = instance is null ? NullState.NotNull : CachedValue(instance).NullState;
        return instanceState switch
        {
            NullState.Null => value.MakeNull(),
            NullState.Invalid => PointsTo.Invalid,
            _ => value,
        };
    }

    private PointsTo VisitAssignment(IAssignmentOperation operation, object? argument)
    {
        Visit(operation.Target, argument);
        PointsTo value = Visit(operation.Value, argument);
        AssignToTargetOf(operation.Target, operation.Value, value);
        EscapeIfStored(operation.Target, operation.Value, operation);
        return value;
    }

    private void AssignToTargetOf(IOperation target, IOperation valueOperation, PointsTo value)
    {
        if (target is not IFlowCaptureReferenceOperation reference)
        {
            AssignTo(target, valueOperation, value);
            return;
        }

        PointsTo captured = CachedValue(reference);
        if (captured.Kind != PointsToKind.Captures || captured.Captures.IsEmpty)
        {
            return;
        }

        bool single = captured.Captures.Count == 1 || HasUniqueCapturedEntity(captured.Captures);
        foreach (IOperation capturedTarget in single ? captured.Captures.Take(1) : captured.Captures)
        {
            AssignTo(capturedTarget, valueOperation, value, mayBeAssignment: !single);
        }
    }

    private bool HasUniqueCapturedEntity(ImmutableHashSet<IOperation> captures)
    {
        FlowEntity? unique = null;
        foreach (IOperation captured in captures)
        {
            if (!TryGetEntity(captured, out FlowEntity entity) || (unique is not null && !unique.Equals(entity)))
            {
                return false;
            }

            unique = entity;
        }

        return unique is not null;
    }

    private void AssignTo(IOperation target, IOperation? valueOperation, PointsTo value, bool mayBeAssignment = false)
    {
        if (TryGetEntity(target, out FlowEntity entity))
        {
            if (!entity.IsTracked)
            {
                value = PointsTo.Unknown;
            }
            else if (mayBeAssignment)
            {
                value = PointsTo.Merge(ValueOf(entity), value);
            }

            AssignToEntity(entity, valueOperation, value);
        }

        if (valueOperation is not null)
        {
            EscapeIfStored(target, valueOperation, valueOperation);
        }
    }

    private void AssignToEntity(FlowEntity target, IOperation? valueOperation, PointsTo value)
    {
        if (TypeFacts.HasValueCopySemantics(target.Type))
        {
            foreach (FlowEntity child in ChildrenOf(target.InstanceLocation).Where(child => child.HasAncestor(target)).ToArray())
            {
                ResetEntity(child);
            }

            CopyValueTypeMembers(target, valueOperation);
        }

        SetValue(target, value);
    }

    private void ResetEntity(FlowEntity entity)
    {
        if (!IsLValueCapture(entity))
        {
            SetValue(entity, PointsTo.Unknown);
        }
    }

    private void CopyValueTypeMembers(FlowEntity target, IOperation? valueOperation)
    {
        IEnumerable<FlowEntity> members;
        if (valueOperation is not null && TryGetEntity(valueOperation, out FlowEntity source))
        {
            if (!TypeFacts.HasValueCopySemantics(source.Type) || source.Type.IsReferenceType)
            {
                return;
            }

            members = ChildrenOf(source.InstanceLocation).Where(child => child.HasAncestor(source));
        }
        else if (valueOperation is not null)
        {
            members = ChildrenOf(CachedValue(valueOperation));
        }
        else
        {
            return;
        }

        foreach (FlowEntity member in members.ToArray())
        {
            SetValue(member.WithNewRoot(target), ValueOf(member));
        }
    }

    private void Deconstruct(IOperation target, FlowEntity[] assigned)
    {
        if (target is IDeclarationExpressionOperation declaration)
        {
            target = declaration.Expression;
        }

        if (target is not ITupleOperation tuple || TupleElementEntities(tuple) is not { IsEmpty: false } elements)
        {
            return;
        }

        for (int index = 0; index < tuple.Elements.Length; index++)
        {
            if (tuple.Elements[index] is ITupleOperation nested)
            {
                Deconstruct(nested, assigned);
            }
            else if (TryGetEntity(tuple.Elements[index], out FlowEntity entity))
            {
                FlowEntity? source = assigned.FirstOrDefault(candidate => IsMatchingElement(elements[index], candidate));
                AssignToEntity(entity, null, source is null ? PointsTo.Unknown : ValueOf(source));
            }
        }
    }

    private ImmutableArray<FlowEntity> TupleElementEntities(ITupleOperation operation)
    {
        if (_tupleElements.TryGetValue(operation, out ImmutableArray<FlowEntity> cached))
        {
            return cached;
        }

        ImmutableArray<FlowEntity> elements = CreateTupleElementEntities(operation);
        _tupleElements[operation] = elements;
        return elements;
    }

    private ImmutableArray<FlowEntity> CreateTupleElementEntities(ITupleOperation operation)
    {
        if (operation.Type is not INamedTypeSymbol { IsTupleType: true } tupleType || tupleType.TupleElements.IsDefault)
        {
            return ImmutableArray<FlowEntity>.Empty;
        }

        INamedTypeSymbol underlying = tupleType.TupleUnderlyingType ?? tupleType;
        PointsTo instanceLocation = CachedValue(operation);
        FlowEntity? parent = null;
        if (ParentTupleOf(operation, out IOperation? element) is { } parentTuple && TupleElementEntities(parentTuple) is { IsEmpty: false } parentElements)
        {
            int index = parentTuple.Elements.IndexOf(element!);
            if (index >= 0)
            {
                parent = parentElements[index];
                instanceLocation = parent.InstanceLocation;
            }
        }

        parent ??= FlowEntity.ForMember(underlying, ImmutableArray<object>.Empty, underlying, instanceLocation, null);
        var builder = ImmutableArray.CreateBuilder<FlowEntity>(tupleType.TupleElements.Length);
        foreach (IFieldSymbol field in tupleType.TupleElements)
        {
            if (underlying.GetMembers(field.CorrespondingTupleField!.Name).OfType<IFieldSymbol>().FirstOrDefault() is not { } mapped)
            {
                return ImmutableArray<FlowEntity>.Empty;
            }

            builder.Add(FlowEntity.ForMember(mapped, ImmutableArray<object>.Empty, mapped.Type, instanceLocation, parent));
        }

        return builder.MoveToImmutable();
    }

    private void RecordCaptureCopy(IFlowCaptureOperation operation, FlowEntity capture)
    {
        if (_captureCopies.ContainsKey(operation.Id) || !TryGetEntity(operation.Value, out FlowEntity captured) || captured.CaptureKey is not null
            || capture.Type.IsValueType != captured.Type.IsValueType)
        {
            return;
        }

        if (operation.Value is IConversionOperation conversion && !CachedValue(conversion).Equals(CachedValue(conversion.Operand)))
        {
            return;
        }

        _captureCopies.Add(operation.Id, captured);
    }

    // A native value used as an indexer's key (dictionary[handle] = state) is kept by the collection as its value is.
    private void EscapeNativeKeys(IOperation target)
    {
        if (target is IPropertyReferenceOperation { Arguments.IsEmpty: false } indexer)
        {
            foreach (IArgumentOperation key in indexer.Arguments.Where(key => _types.IsReleasedNative(key.Value.Type)))
            {
                EscapeThrough(key, key.Value);
            }
        }
    }

    private void EscapeIfStored(IOperation target, IOperation value, IOperation escaping)
    {
        // A value assigned to a field, a property or an array element leaves the method (CA2000 follows FxCop here). A
        // native value stored in a static field is kept for the process only when it is a library handle and a native
        // owner class holds the field; any other native value stored in a static field stays this method's to release.
        if (target is IMemberReferenceOperation || target.Kind == OperationKind.ArrayElementReference)
        {
            EscapeThrough(escaping, value);
            EscapeNativeKeys(target);
            if (target is IFieldReferenceOperation { Field.IsStatic: true } kept && _escapes.TryGetValue(escaping, out HashSet<ObjectLocation>? escaped))
            {
                bool keeps = _types.KeepsForProcess(kept.Field);
                escaped.RemoveWhere(location => _types.IsReleasedNative(location.Type) && !(keeps && NativeThings.IsLibraryLoad(location.Creation)));
            }
        }
    }
}
