// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// One place a declaration carries a native value (<c>nint</c>, <c>nuint</c>, a pointer or a function pointer), as the
/// native-value confinement rule (DN0113) reads it: the member, where in it the value appears, the type, and why it is
/// not allowed there. A private field of a class has no reason yet: whether that class creates and releases it is known
/// only at the compilation's end.
/// </summary>
internal sealed class NativeValueAppearance
{
    /// <summary>Initializes a new instance of the <see cref="NativeValueAppearance"/> class.</summary>
    /// <param name="member">The declared member, type or parameter.</param>
    /// <param name="place">Where in it the value appears.</param>
    /// <param name="type">The type that carries the value.</param>
    /// <param name="why">Why it is not allowed there, or null for a private field of a class.</param>
    public NativeValueAppearance(ISymbol member, NativeValuePlace place, ITypeSymbol type, string? why)
    {
        Member = member;
        Place = place;
        Type = type;
        Why = why;
    }

    /// <summary>Gets the declared member, type or parameter.</summary>
    public ISymbol Member { get; }

    /// <summary>Gets where in the member the value appears.</summary>
    public NativeValuePlace Place { get; }

    /// <summary>Gets the type that carries the value.</summary>
    public ITypeSymbol Type { get; }

    /// <summary>Gets why the value is not allowed there; null for a private field of a class, which is decided later.</summary>
    public string? Why { get; }

    /// <summary>Gets how the reports name the place.</summary>
    public string PlaceName => Place switch
    {
        NativeValuePlace.Field => "field",
        NativeValuePlace.Property => "property",
        NativeValuePlace.Parameter => "parameter",
        NativeValuePlace.Return => "return type",
        NativeValuePlace.Record => "record member",
        NativeValuePlace.InterfaceMember => "interface member",
        _ => "base type",
    };
}
