// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// One storage place an analyzed method reads and writes (DN0109): a local, a parameter, a static member, a flow
/// capture of the control flow graph, the method's own instance, or a field, property or element of some instance. A
/// member of an instance is identified, as in CA2000, by the objects its instance may be (the instance location) and, for
/// a member of a value type, by the value it belongs to (the parent).
/// </summary>
internal sealed class FlowEntity : IEquatable<FlowEntity>
{
    private readonly int _hash;

    private FlowEntity(
        ISymbol? symbol,
        ImmutableArray<object> indices,
        object? captureKey,
        PointsTo instanceLocation,
        ITypeSymbol type,
        FlowEntity? parent,
        bool isThis)
    {
        Symbol = symbol;
        Indices = indices;
        CaptureKey = captureKey;
        InstanceLocation = instanceLocation;
        Type = type;
        Parent = parent;
        IsThis = isThis;
        _hash = ComputeHash();
    }

    /// <summary>Gets the local, parameter, field, property or event, if the entity is one.</summary>
    public ISymbol? Symbol { get; }

    /// <summary>Gets the element indices: an <see cref="int"/> constant or the index operation.</summary>
    public ImmutableArray<object> Indices { get; }

    /// <summary>Gets the flow capture this entity is, keyed by its graph and capture identifier.</summary>
    public object? CaptureKey { get; }

    /// <summary>Gets the objects the entity's instance may be.</summary>
    public PointsTo InstanceLocation { get; }

    /// <summary>Gets the entity's type.</summary>
    public ITypeSymbol Type { get; }

    /// <summary>Gets the value-type value this entity is a member of.</summary>
    public FlowEntity? Parent { get; }

    /// <summary>Gets a value indicating whether this is the method's own instance.</summary>
    public bool IsThis { get; }

    /// <summary>Gets a value indicating whether this is a member or element of some instance, rather than a variable.</summary>
    public bool IsChildOrInstanceMember => !IsThis && (Symbol is null ? !Indices.IsEmpty : Symbol.Kind is not (SymbolKind.Parameter or SymbolKind.Local) && !Symbol.IsStatic);

    /// <summary>Gets a value indicating whether the instance this entity belongs to is unknown.</summary>
    public bool HasUnknownInstanceLocation => InstanceLocation.Kind is PointsToKind.Unknown or PointsToKind.UnknownNull or PointsToKind.UnknownNotNull;

    /// <summary>Gets a value indicating whether the analysis keeps a value for this entity: CA2000's partial points-to
    /// analysis keeps variables and members of value types, never members of reference-type instances.</summary>
    public bool IsTracked => !IsChildOrInstanceMember || (Parent is not null && TypeFacts.HasValueCopySemantics(Parent.Type));

    /// <summary>Makes the entity of a variable: a local, a parameter or a static member.</summary>
    /// <param name="symbol">The symbol.</param>
    /// <param name="type">Its type.</param>
    /// <param name="instanceLocation">The object that identifies it.</param>
    /// <returns>The entity.</returns>
    public static FlowEntity ForVariable(ISymbol symbol, ITypeSymbol type, PointsTo instanceLocation) =>
        new(symbol, ImmutableArray<object>.Empty, null, instanceLocation, type, null, false);

    /// <summary>Makes the entity of a flow capture.</summary>
    /// <param name="graph">The control flow graph the capture belongs to.</param>
    /// <param name="id">The capture.</param>
    /// <param name="type">The captured value's type.</param>
    /// <returns>The entity.</returns>
    public static FlowEntity ForCapture(ControlFlowGraph graph, CaptureId id, ITypeSymbol type)
    {
        var key = new CaptureKeyValue(graph, id);
        return new FlowEntity(null, ImmutableArray<object>.Empty, key, PointsTo.To(ObjectLocation.OfMember(key, type), mayBeNull: false), type, null, false);
    }

    /// <summary>Makes the entity of the method's own instance.</summary>
    /// <param name="type">The containing type.</param>
    /// <param name="instanceLocation">The instance's object.</param>
    /// <returns>The entity.</returns>
    public static FlowEntity ForThis(ITypeSymbol type, PointsTo instanceLocation) =>
        new(type, ImmutableArray<object>.Empty, null, instanceLocation, type, null, true);

    /// <summary>Makes the entity of a member or element of an instance.</summary>
    /// <param name="symbol">The member, if any.</param>
    /// <param name="indices">The element indices.</param>
    /// <param name="type">Its type.</param>
    /// <param name="instanceLocation">The objects the instance may be.</param>
    /// <param name="parent">The value-type value it is a member of.</param>
    /// <returns>The entity.</returns>
    public static FlowEntity ForMember(ISymbol? symbol, ImmutableArray<object> indices, ITypeSymbol type, PointsTo instanceLocation, FlowEntity? parent) =>
        new(symbol, indices, null, instanceLocation, type, parent, false);

    /// <summary>Returns whether this is a flow capture of the given graph.</summary>
    /// <param name="graph">The graph.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public bool IsCaptureOf(ControlFlowGraph graph) => CaptureKey is CaptureKeyValue key && key.Belongs(graph);

    /// <summary>Returns this member re-rooted under another value-type value, as a value-type copy moves its members.</summary>
    /// <param name="newRoot">The value the copy is assigned to.</param>
    /// <returns>The member of the new value.</returns>
    public FlowEntity WithNewRoot(FlowEntity newRoot)
    {
        if (Parent is null)
        {
            return newRoot;
        }

        FlowEntity parent = Parent.WithNewRoot(newRoot);
        return new FlowEntity(Symbol, Indices, CaptureKey, newRoot.InstanceLocation, Type, parent, false);
    }

    /// <summary>Returns whether this entity is a member, at any depth, of the given value.</summary>
    /// <param name="ancestor">The value.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public bool HasAncestor(FlowEntity ancestor)
    {
        for (FlowEntity? current = Parent; current is not null; current = current.Parent)
        {
            if (current.Equals(ancestor))
            {
                return true;
            }
        }

        return false;
    }

    /// <inheritdoc />
    public bool Equals(FlowEntity? other) =>
        other is not null
        && (ReferenceEquals(this, other)
            || (_hash == other._hash
                && IsThis == other.IsThis
                && SymbolEqualityComparer.Default.Equals(Symbol, other.Symbol)
                && Indices.SequenceEqual(other.Indices)
                && Equals(CaptureKey, other.CaptureKey)
                && InstanceLocation.Equals(other.InstanceLocation)
                && SymbolEqualityComparer.Default.Equals(Type, other.Type)
                && Equals(Parent, other.Parent)));

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as FlowEntity);

    /// <inheritdoc />
    public override int GetHashCode() => _hash;

    private int ComputeHash()
    {
        var hash = SymbolEqualityComparer.Default.GetHashCode(Symbol);
        foreach (object index in Indices)
        {
            hash = (hash * 31) + index.GetHashCode();
        }

        hash = (hash * 31) + (CaptureKey is null ? 0 : CaptureKey.GetHashCode());
        hash = (hash * 31) + InstanceLocation.GetHashCode();
        hash = (hash * 31) + (Parent is null ? 0 : Parent.GetHashCode());
        return (hash * 2) + (IsThis ? 1 : 0);
    }

    /// <summary>
    /// The identity of a flow capture: its graph and its identifier, since identifiers repeat across graphs.
    /// </summary>
    private sealed class CaptureKeyValue : IEquatable<CaptureKeyValue>
    {
        private readonly ControlFlowGraph _graph;
        private readonly CaptureId _id;

        public CaptureKeyValue(ControlFlowGraph graph, CaptureId id)
        {
            _graph = graph;
            _id = id;
        }

        public bool Belongs(ControlFlowGraph graph) => ReferenceEquals(_graph, graph);

        public bool Equals(CaptureKeyValue? other) => other is not null && ReferenceEquals(_graph, other._graph) && _id.Equals(other._id);

        public override bool Equals(object? obj) => Equals(obj as CaptureKeyValue);

        public override int GetHashCode() => _id.GetHashCode();
    }
}
