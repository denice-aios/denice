// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// Reads where one declaration carries a native value (<see cref="NativeThings.CarriesRaw(ITypeSymbol)"/>) for the native-value
/// confinement rule (DN0113). Tim's rule: "A native value (nint, nuint, a pointer or a function pointer) may exist only as
/// a private field of the one class that creates it and releases it. [...] Nowhere else may a native value appear: not in
/// another class's field, internal or private, and not in a property, parameter, return type, record or interface." Not
/// read: a P/Invoke declaration (its parameters and return), a field of a byte-for-byte native struct
/// (<c>[StructLayout(Sequential)]</c> or <c>[StructLayout(Explicit)]</c>), a constant, and what lives inside a method
/// (locals, lambdas, local functions). Implicit members the compiler makes (a record's <c>Deconstruct</c>, a backing
/// field) are read through what declares them.
/// </summary>
internal static class NativeValueDeclarations
{
    private const string OnlyAPrivateField = "only a private field of the one class that creates and releases it may hold a native value";

    /// <summary>Returns every place a declared symbol carries a native value.</summary>
    /// <param name="symbol">A named type, field, property or method declared in source.</param>
    /// <returns>The appearances.</returns>
    public static IEnumerable<NativeValueAppearance> Of(ISymbol symbol)
    {
        if (symbol.IsImplicitlyDeclared && !IsPositionalProperty(symbol))
        {
            return Enumerable.Empty<NativeValueAppearance>();
        }

        return symbol switch
        {
            INamedTypeSymbol type => OfType(type),
            IFieldSymbol field => OfField(field),
            IPropertySymbol property => OfProperty(property),
            IMethodSymbol method => OfMethod(method),
            _ => Enumerable.Empty<NativeValueAppearance>(),
        };
    }

    private static bool IsPositionalProperty(ISymbol symbol) => symbol is IPropertySymbol property && StoredSlot.PositionalParameterOf(property) is not null;

    // A record's and an interface's members are named for their type; any other member for itself.
    private static NativeValuePlace PlaceIn(INamedTypeSymbol? container, NativeValuePlace own) => container switch
    {
        { TypeKind: TypeKind.Interface } => NativeValuePlace.InterfaceMember,
        { IsRecord: true } => NativeValuePlace.Record,
        _ => own,
    };

    private static IEnumerable<NativeValueAppearance> OfType(INamedTypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Delegate && type.DelegateInvokeMethod is { } invoke)
        {
            foreach (NativeValueAppearance appearance in Signature(type, invoke, OnlyAPrivateField))
            {
                yield return appearance;
            }
        }

        // A record's own IEquatable<itself> is the compiler's equality, not a declaration: its base and members are read.
        foreach (INamedTypeSymbol inherited in new[] { type.BaseType }.Concat(type.Interfaces).OfType<INamedTypeSymbol>()
            .Where(inherited => !IsOwnEquality(type, inherited))
            .Where(NativeThings.CarriesRaw))
        {
            yield return new NativeValueAppearance(type, PlaceIn(type, NativeValuePlace.BaseType), inherited, OnlyAPrivateField);
        }
    }

    private static bool IsOwnEquality(INamedTypeSymbol type, INamedTypeSymbol inherited) =>
        type.IsRecord
        && WellKnownType.Is(inherited.OriginalDefinition, "System", "IEquatable")
        && SymbolEqualityComparer.Default.Equals(inherited.TypeArguments[0], type);

    private static IEnumerable<NativeValueAppearance> OfField(IFieldSymbol field)
    {
        INamedTypeSymbol container = field.ContainingType;
        if (field.IsConst || field.AssociatedSymbol is not null || !NativeThings.CarriesRaw(field.Type)
            || (container.TypeKind == TypeKind.Struct && NativeTypes.HasNativeLayout(container)))
        {
            yield break;
        }

        string? why = container switch
        {
            { TypeKind: TypeKind.Interface } => "an interface is not the one class that creates and releases it",
            { IsRecord: true } => "a record is not the one class that creates and releases it",
            { TypeKind: TypeKind.Struct } => "a struct that is not a [StructLayout] native struct is not the one class that creates and releases it",
            _ when field.DeclaredAccessibility != Accessibility.Private => "not private (it is " + AccessibilityName(field.DeclaredAccessibility) + ")",
            _ => null,
        };
        yield return new NativeValueAppearance(field, PlaceIn(container, NativeValuePlace.Field), field.Type, why);
    }

    private static IEnumerable<NativeValueAppearance> OfProperty(IPropertySymbol property)
    {
        NativeValuePlace place = PlaceIn(property.ContainingType, NativeValuePlace.Property);
        return new[] { property.Type }.Concat(property.Parameters.Select(parameter => parameter.Type))
            .Where(NativeThings.CarriesRaw)
            .Select(type => new NativeValueAppearance(property, place, type, OnlyAPrivateField));
    }

    private static IEnumerable<NativeValueAppearance> OfMethod(IMethodSymbol method)
    {
        if (method.MethodKind is MethodKind.PropertyGet or MethodKind.PropertySet or MethodKind.EventAdd or MethodKind.EventRemove
                or MethodKind.EventRaise or MethodKind.DelegateInvoke or MethodKind.LocalFunction or MethodKind.AnonymousFunction
            || PInvoke.IsPInvoke(method)
            || (method.ContainingType.IsRecord && method.Parameters.Any(StoredSlot.IsPrimaryConstructorParameter)))
        {
            return Enumerable.Empty<NativeValueAppearance>();
        }

        string why = IsUnmanagedCallersOnly(method)
            ? "a native callback ([UnmanagedCallersOnly]) is not a P/Invoke declaration; " + OnlyAPrivateField
            : OnlyAPrivateField;
        return Signature(method, method, why);
    }

    // The return and the parameters of a method or a delegate's Invoke, reported on the declared method or delegate.
    private static IEnumerable<NativeValueAppearance> Signature(ISymbol declared, IMethodSymbol method, string why)
    {
        INamedTypeSymbol? container = declared is INamedTypeSymbol { TypeKind: TypeKind.Delegate } ? null : method.ContainingType;
        if (NativeThings.CarriesRaw(method.ReturnType))
        {
            yield return new NativeValueAppearance(declared, PlaceIn(container, NativeValuePlace.Return), method.ReturnType, why);
        }

        foreach (IParameterSymbol parameter in method.Parameters.Where(parameter => NativeThings.CarriesRaw(parameter.Type)))
        {
            yield return new NativeValueAppearance(
                declared is INamedTypeSymbol ? declared : parameter,
                PlaceIn(container, NativeValuePlace.Parameter),
                parameter.Type,
                why);
        }
    }

    private static bool IsUnmanagedCallersOnly(IMethodSymbol method) =>
        method.GetAttributes().Any(attribute => WellKnownType.Is(attribute.AttributeClass, KnownNamespaces.SystemRuntimeInteropServices, "UnmanagedCallersOnlyAttribute"));

    private static string AccessibilityName(Accessibility accessibility) => accessibility switch
    {
        Accessibility.Public => "public",
        Accessibility.Internal => "internal",
        Accessibility.Protected => "protected",
        Accessibility.ProtectedOrInternal => "protected internal",
        Accessibility.ProtectedAndInternal => "private protected",
        _ => accessibility.ToString(),
    };
}
