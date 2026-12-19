// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// One object an analyzed method can hold a reference to (DN0109): an object made by an operation (a creation, an
/// invocation's result, an <c>out</c> argument), a parameter's object on entry, the method's own instance, or the unknown
/// object a field or property of some instance holds. Only an object made by an operation can be reported. The call stack
/// separates the objects one operation makes in each interprocedural call that reaches it, as CA2000 does.
/// </summary>
internal sealed class ObjectLocation : IEquatable<ObjectLocation>
{
    private readonly int _hash;

    private ObjectLocation(
        ObjectLocationKind kind,
        IOperation? creation,
        ImmutableStack<IOperation> callStack,
        ISymbol? symbol,
        object? memberKey,
        ITypeSymbol? type)
    {
        Kind = kind;
        Creation = creation;
        CallStack = callStack;
        Symbol = symbol;
        MemberKey = memberKey;
        Type = type;
        _hash = ComputeHash();
    }

    /// <summary>Gets the location of the null reference.</summary>
    public static ObjectLocation Null { get; } = new(ObjectLocationKind.Null, null, ImmutableStack<IOperation>.Empty, null, null, null);

    /// <summary>Gets the location of a value with no object: a constant or a value type.</summary>
    public static ObjectLocation None { get; } = new(ObjectLocationKind.None, null, ImmutableStack<IOperation>.Empty, null, null, null);

    /// <summary>Gets what kind of object this is.</summary>
    public ObjectLocationKind Kind { get; }

    /// <summary>Gets the operation that made the object, for an object made by an operation.</summary>
    public IOperation? Creation { get; }

    /// <summary>Gets the interprocedural call stack the object was made in, innermost call first.</summary>
    public ImmutableStack<IOperation> CallStack { get; }

    /// <summary>Gets the parameter, or the method's containing type for its own instance.</summary>
    public ISymbol? Symbol { get; }

    /// <summary>Gets the key of the field or property entity whose unknown object this is.</summary>
    public object? MemberKey { get; }

    /// <summary>Gets the object's static type.</summary>
    public ITypeSymbol? Type { get; }

    /// <summary>Gets a value indicating whether this is the null reference.</summary>
    public bool IsNull => Kind == ObjectLocationKind.Null;

    /// <summary>Gets a value indicating whether this is the location of a value with no object.</summary>
    public bool IsNone => Kind == ObjectLocationKind.None;

    /// <summary>Makes the location of the object an operation makes.</summary>
    /// <param name="creation">The operation.</param>
    /// <param name="type">The object's type.</param>
    /// <param name="callStack">The interprocedural call stack the operation runs in.</param>
    /// <returns>The location.</returns>
    public static ObjectLocation Created(IOperation creation, ITypeSymbol type, ImmutableStack<IOperation> callStack) =>
        new(ObjectLocationKind.Created, creation, callStack, null, null, type);

    /// <summary>Makes the location of a parameter's object on entry, or of the method's own instance.</summary>
    /// <param name="symbol">The parameter, or the containing type for the instance.</param>
    /// <param name="type">The object's type.</param>
    /// <param name="callStack">The interprocedural call stack the method runs in.</param>
    /// <returns>The location.</returns>
    public static ObjectLocation OfSymbol(ISymbol symbol, ITypeSymbol type, ImmutableStack<IOperation> callStack) =>
        new(ObjectLocationKind.Symbol, null, callStack, symbol, null, type);

    /// <summary>Makes the location of the unknown object a field or property entity holds.</summary>
    /// <param name="memberKey">The entity.</param>
    /// <param name="type">The member's type.</param>
    /// <returns>The location.</returns>
    public static ObjectLocation OfMember(object memberKey, ITypeSymbol type) =>
        new(ObjectLocationKind.Member, null, ImmutableStack<IOperation>.Empty, null, memberKey, type);

    /// <summary>Returns the outermost call of the stack the object was made in, or the creation when it was made in the
    /// analyzed method itself.</summary>
    /// <returns>The operation.</returns>
    public IOperation? OutermostCreation() => CallStack.IsEmpty ? Creation : CallStack.Peek();

    /// <inheritdoc />
    public bool Equals(ObjectLocation? other) =>
        other is not null
        && (ReferenceEquals(this, other)
            || (_hash == other._hash
                && Kind == other.Kind
                && ReferenceEquals(Creation, other.Creation)
                && CallStack.SequenceEqual(other.CallStack)
                && SymbolEqualityComparer.Default.Equals(Symbol, other.Symbol)
                && Equals(MemberKey, other.MemberKey)
                && SymbolEqualityComparer.Default.Equals(Type, other.Type)));

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as ObjectLocation);

    /// <inheritdoc />
    public override int GetHashCode() => _hash;

    private int ComputeHash()
    {
        var hash = (int)Kind;
        hash = (hash * 31) + (Creation is null ? 0 : Creation.GetHashCode());
        foreach (IOperation call in CallStack)
        {
            hash = (hash * 31) + call.GetHashCode();
        }

        hash = (hash * 31) + SymbolEqualityComparer.Default.GetHashCode(Symbol);
        hash = (hash * 31) + (MemberKey is null ? 0 : EqualityComparer<object>.Default.GetHashCode(MemberKey));
        return (hash * 31) + SymbolEqualityComparer.Default.GetHashCode(Type);
    }
}
