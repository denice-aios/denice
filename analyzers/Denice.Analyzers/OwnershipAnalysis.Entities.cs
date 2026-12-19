// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// The entities DN0109's flow analysis reads and writes, and their values: which operation names which entity, which
/// entities keep a value (variables and members of value types, as CA2000's partial points-to analysis keeps), and the
/// default value of an entity nothing has been assigned to. A raw native value (<c>nint</c>, <c>nuint</c>, a pointer) is
/// kept as a reference is, so a field or parameter holding one has an object of its own.
/// </summary>
internal sealed partial class OwnershipAnalysis
{
    private readonly Dictionary<IOperation, FlowEntity?> _entities = new();

    private static ImmutableArray<object> IndicesOf(IEnumerable<IOperation> indices) =>
        indices.Select(index => index.ConstantValue is { HasValue: true, Value: int constant } ? (object)constant : index).ToImmutableArray();

    private static bool TracksMemberOf(IPropertyReferenceOperation reference) =>
        !reference.Arguments.IsEmpty
        || reference.Property.IsReadOnly
        || TypeFacts.BackingFieldOf(reference.Property) is not null;

    private static ISymbol MemberSymbolOf(IFieldReferenceOperation reference)
    {
        if (reference.Field.CorrespondingTupleField is not { } tupleField)
        {
            return reference.Field;
        }

        INamedTypeSymbol? underlying = reference.Field.ContainingType.TupleUnderlyingType ?? reference.Field.ContainingType;
        return underlying.GetMembers(tupleField.Name).OfType<IFieldSymbol>().FirstOrDefault() ?? (ISymbol)reference.Field;
    }

    private static PointsTo DefaultValueOf(FlowEntity entity)
    {
        if (entity.Symbol is ILocalSymbol or IParameterSymbol { RefKind: RefKind.Out } || entity.CaptureKey is not null)
        {
            return PointsTo.Undefined;
        }

        if (TypeFacts.IsNonNullableValueType(entity.Type) && !NativeThings.IsRawValue(entity.Type))
        {
            return PointsTo.NoLocation;
        }

        return entity.HasUnknownInstanceLocation ? PointsTo.Unknown : PointsTo.To(ObjectLocation.OfMember(entity, entity.Type), mayBeNull: true);
    }

    private static void RemoveWithChildren(OwnershipState state, FlowEntity entity)
    {
        if (!state.Values.Remove(entity) || !TypeFacts.HasValueCopySemantics(entity.Type))
        {
            return;
        }

        foreach (FlowEntity child in state.Values.Keys.Where(child => child.HasAncestor(entity) && child.InstanceLocation.Equals(entity.InstanceLocation)).ToArray())
        {
            state.Values.Remove(child);
        }
    }

    // A raw native value (nint, a pointer) is tracked as a reference is: the native thing it names is one object, whatever
    // copies of the value hold it.
    // A struct that carries a native thing (a record struct holding a Handle) is tracked too, so a member read off one a
    // call returned still names where it came from.
    private bool ShouldTrack(ITypeSymbol? type) =>
        TypeFacts.CanHoldNull(type) || _types.IsDisposable(type) || NativeThings.IsRawValue(type)
        || (type is INamedTypeSymbol { TypeKind: TypeKind.Struct, SpecialType: SpecialType.None } carrier
            && carrier.GetMembers().OfType<IFieldSymbol>().Any(field => !field.IsStatic && _types.Natives.Carries(field.Type)));

    private bool TracksEntity(FlowEntity entity) =>
        ((ShouldTrack(entity.Type) || IsLValueCapture(entity) || entity.IsThis) && entity.IsTracked) || IsTrackedField(entity);

    /// <summary>
    /// Returns whether an entity is a tracked instance field of the analyzed method's object: CA2213 analyzes a Dispose
    /// method with complete points-to analysis, which follows what those fields hold.
    /// </summary>
    private bool IsTrackedField(FlowEntity entity) =>
        entity.Symbol is IFieldSymbol { IsStatic: false } field && _run.TrackedFields.Contains(field) && entity.InstanceLocation.Equals(_thisValue);

    private bool IsLValueCapture(FlowEntity entity) =>
        entity.CaptureKey is not null && _lvalueCaptures.Any(id => IsCapture(entity, id));

    private FlowEntity VariableEntity(ISymbol symbol, ITypeSymbol type)
    {
        if (!_symbolLocations.TryGetValue(symbol, out PointsTo? location))
        {
            location = PointsTo.To(ObjectLocation.OfSymbol(symbol, type, ImmutableStack<IOperation>.Empty), mayBeNull: false);
            _symbolLocations.Add(symbol, location);
        }

        return FlowEntity.ForVariable(symbol, type, location);
    }

    private FlowEntity CaptureEntity(CaptureId id, ITypeSymbol? type) =>
        FlowEntity.ForCapture(_frame.Graph, id, type ?? _run.Compilation.GetSpecialType(SpecialType.System_Object));

    private bool TryGetEntity(IOperation operation, out FlowEntity entity)
    {
        if (!_entities.TryGetValue(operation, out FlowEntity? found))
        {
            found = CreateEntity(operation);
            _entities[operation] = found;
        }

        entity = found!;
        return found is not null;
    }

    private FlowEntity? CreateEntity(IOperation operation) => operation switch
    {
        ILocalReferenceOperation local => VariableEntity(local.Local, local.Local.Type),
        IParameterReferenceOperation parameter => VariableEntity(parameter.Parameter, parameter.Parameter.Type),
        IFieldReferenceOperation field => MemberEntity(MemberSymbolOf(field), ImmutableArray<object>.Empty, field.Type, field.Instance),
        IEventReferenceOperation @event => MemberEntity(@event.Member, ImmutableArray<object>.Empty, @event.Type, @event.Instance),
        IPropertyReferenceOperation property when TrackedFieldOf(property) is { } backing =>
            MemberEntity(backing, ImmutableArray<object>.Empty, property.Type, property.Instance),
        IPropertyReferenceOperation property when TracksMemberOf(property) =>
            MemberEntity(property.Property, IndicesOf(property.Arguments.Select(argument => argument.Value)), property.Type, property.Instance),
        IArrayElementReferenceOperation element => MemberEntity(null, IndicesOf(element.Indices), element.Type, element.ArrayReference),
        IInstanceReferenceOperation when !_insideAnonymousObject => _this,
        IConversionOperation conversion => EntityOrNull(conversion.Operand),
        IParenthesizedOperation parenthesized => EntityOrNull(parenthesized.Operand),
        IArgumentOperation argument => EntityOrNull(argument.Value),
        IFlowCaptureOperation capture => CaptureEntity(capture.Id, capture.Value.Type),
        IFlowCaptureReferenceOperation reference => CaptureEntity(reference.Id, reference.Type),
        IDeclarationExpressionOperation { Expression: ILocalReferenceOperation local } => VariableEntity(local.Local, local.Local.Type),
        IDeclarationPatternOperation { DeclaredSymbol: ILocalSymbol declared } => VariableEntity(declared, declared.Type),
        IRecursivePatternOperation { DeclaredSymbol: ILocalSymbol declared } => VariableEntity(declared, declared.Type),
        _ => null,
    };

    private FlowEntity? EntityOrNull(IOperation operation) => TryGetEntity(operation, out FlowEntity entity) ? entity : null;

    private FlowEntity? MemberEntity(ISymbol? symbol, ImmutableArray<object> indices, ITypeSymbol? type, IOperation? instance)
    {
        if (type is null || (symbol is null && indices.IsEmpty))
        {
            return null;
        }

        if (instance?.Type is null)
        {
            return symbol is null ? null : VariableEntity(symbol, type);
        }

        if (instance.Type.IsValueType)
        {
            return ValueTypeMember(symbol, indices, type, instance);
        }

        PointsTo instanceLocation = CachedValue(instance);
        if (instanceLocation.Kind == PointsToKind.Known && instanceLocation.Locations.Count > 1 && !TryGetEntity(instance, out _))
        {
            instanceLocation = instanceLocation.NullState switch
            {
                NullState.Null => PointsTo.UnknownNull,
                NullState.NotNull => PointsTo.UnknownNotNull,
                _ => PointsTo.Unknown,
            };
        }

        return FlowEntity.ForMember(symbol, indices, type, instanceLocation, null);
    }

    private FlowEntity? ValueTypeMember(ISymbol? symbol, ImmutableArray<object> indices, ITypeSymbol type, IOperation instance)
    {
        if (TryGetEntity(instance, out FlowEntity parent) && parent.Type.IsValueType)
        {
            return FlowEntity.ForMember(symbol, indices, type, parent.InstanceLocation, parent);
        }

        PointsTo instanceLocation = CachedValue(instance);
        return instanceLocation.Equals(PointsTo.NoLocation) ? null : FlowEntity.ForMember(symbol, indices, type, instanceLocation, null);
    }

    private PointsTo ValueOf(FlowEntity entity)
    {
        if (!TracksEntity(entity))
        {
            return ShouldTrack(entity.Type) ? DefaultValueOf(entity) : PointsTo.NoLocation;
        }

        return _state.Values.TryGetValue(entity, out PointsTo? value) ? value : DefaultValueOf(entity);
    }

    private PointsTo DefaultOfType(ITypeSymbol? type) => ShouldTrack(type) ? PointsTo.NullLocation : PointsTo.NoLocation;

    private void SetValue(FlowEntity entity, PointsTo value)
    {
        if (TracksEntity(entity) && value.Kind != PointsToKind.Undefined)
        {
            _state.Values[entity] = value;
        }
    }

    private IEnumerable<FlowEntity> ChildrenOf(PointsTo instanceLocation)
    {
        if (instanceLocation.Kind == PointsToKind.Unknown || instanceLocation.Equals(PointsTo.NoLocation))
        {
            return Enumerable.Empty<FlowEntity>();
        }

        return _state.Values.Keys.Where(entity => entity.IsChildOrInstanceMember && entity.InstanceLocation.Equals(instanceLocation)).ToArray();
    }
}
