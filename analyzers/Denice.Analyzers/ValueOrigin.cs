// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// Where a value stored in a field came from, as the Resource rule (DN0114) and the borrow rule (DN0115) read it: the
/// holder made it (a creation, a call, a native call, or an <c>out</c> argument a call filled), the holder was given it
/// through an <c>[Owned]</c> parameter, or it was handed in (an unmarked or <c>[Borrowed]</c> parameter, a member of
/// another object, or a write made by another type).
/// </summary>
internal sealed class ValueOrigin
{
    private ValueOrigin(ValueOriginKind kind, string detail, IParameterSymbol? parameter)
    {
        Kind = kind;
        Detail = detail;
        Parameter = parameter;
    }

    /// <summary>Gets what kind of origin this is.</summary>
    public ValueOriginKind Kind { get; }

    /// <summary>Gets the origin as the reports name it, for example <c>parameter 'handle'</c>.</summary>
    public string Detail { get; }

    /// <summary>Gets the native call that made the value, when a native call made it (directly or through calls).</summary>
    public IMethodSymbol? Maker { get; private set; }

    /// <summary>Gets the method outside this compilation whose call handed the value back, when such a call did.</summary>
    public IMethodSymbol? Source { get; private set; }

    /// <summary>Gets the parameter the value came from, when it came from one.</summary>
    public IParameterSymbol? Parameter { get; }

    /// <summary>Gets a value indicating whether the holder owns a value of this origin.</summary>
    public bool IsOwned => Kind is ValueOriginKind.Created or ValueOriginKind.OwnedParameter;

    /// <summary>Returns the origin of a value the holder made.</summary>
    /// <param name="detail">What made it.</param>
    /// <returns>The origin.</returns>
    public static ValueOrigin Created(string detail) => new(ValueOriginKind.Created, detail, null);

    /// <summary>Returns the origin of a value a native call made.</summary>
    /// <param name="detail">What made it.</param>
    /// <param name="maker">The native call (the P/Invoke or allocator) that made it.</param>
    /// <returns>The origin.</returns>
    public static ValueOrigin Created(string detail, IMethodSymbol? maker) => new(ValueOriginKind.Created, detail, null) { Maker = maker };

    /// <summary>Returns the origin of a value from a parameter: owned when it is marked <c>[Owned]</c>, handed in otherwise.</summary>
    /// <param name="parameter">The parameter.</param>
    /// <param name="mark">Its mark.</param>
    /// <returns>The origin.</returns>
    public static ValueOrigin From(IParameterSymbol parameter, OwnershipMark mark)
    {
        if (mark == OwnershipMark.Owned)
        {
            return new(ValueOriginKind.OwnedParameter, "[Owned] parameter '" + parameter.Name + "'", parameter);
        }

        string marked = mark == OwnershipMark.Borrowed ? "[Borrowed] parameter '" : "parameter '";
        return new(ValueOriginKind.Handed, marked + parameter.Name + "'", parameter);
    }

    /// <summary>Returns the origin of a raw native value from a call the rule cannot follow.</summary>
    /// <param name="detail">Why it cannot be followed.</param>
    /// <returns>The origin.</returns>
    public static ValueOrigin Undecidable(string detail) => new(ValueOriginKind.Undecidable, detail, null);

    /// <summary>Returns the origin of a value handed in some other way than a parameter.</summary>
    /// <param name="detail">Where it came from.</param>
    /// <returns>The origin.</returns>
    public static ValueOrigin Handed(string detail) => new(ValueOriginKind.Handed, detail, null);

    /// <summary>Returns the origin of a value a call to a method outside this compilation handed back.</summary>
    /// <param name="detail">Where it came from.</param>
    /// <param name="source">The method called.</param>
    /// <returns>The origin.</returns>
    public static ValueOrigin HandedBy(string detail, IMethodSymbol source) => new(ValueOriginKind.Handed, detail, null) { Source = source };
}
