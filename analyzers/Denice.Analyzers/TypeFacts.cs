// Copyright (c) Denice.ai. All rights reserved.

using System.Linq;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// The type questions DN0109's flow analysis asks, answered as CA2000's analysis answers them.
/// </summary>
internal static class TypeFacts
{
    /// <summary>Returns the backing field of an auto-property, or null when the property has none.</summary>
    /// <param name="property">The property.</param>
    /// <returns>The backing field of the property's original definition, or null.</returns>
    public static IFieldSymbol? BackingFieldOf(IPropertySymbol property) =>
        property.OriginalDefinition.ContainingType.GetMembers().OfType<IFieldSymbol>()
            .FirstOrDefault(field => SymbolEqualityComparer.Default.Equals(field.AssociatedSymbol, property.OriginalDefinition));

    /// <summary>Returns whether a value of the type is copied on assignment: a value type, or a string.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public static bool HasValueCopySemantics(ITypeSymbol type) => type.IsValueType || type.SpecialType == SpecialType.System_String;

    /// <summary>Returns whether a value of the type may be null.</summary>
    /// <param name="type">The type, if known.</param>
    /// <returns><see langword="true"/> when it may.</returns>
    public static bool CanHoldNull(ITypeSymbol? type) =>
        type is not null
        && (type.IsReferenceType || IsNullableValueType(type) || type.IsRefLikeType || (type is ITypeParameterSymbol parameter && !parameter.IsValueType));

    /// <summary>Returns whether the type is a value type other than <see cref="Nullable{T}"/>.</summary>
    /// <param name="type">The type, if known.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public static bool IsNonNullableValueType(ITypeSymbol? type) =>
        type is not null && type.IsValueType && type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T;

    /// <summary>Returns whether the type derives from, or implements, the candidate type.</summary>
    /// <param name="type">The type.</param>
    /// <param name="candidate">The base type or interface.</param>
    /// <param name="baseTypesOnly">Whether only base classes count.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public static bool DerivesFrom(ITypeSymbol? type, ITypeSymbol? candidate, bool baseTypesOnly = false)
    {
        if (type is null || candidate is null)
        {
            return false;
        }

        if (!baseTypesOnly && candidate.TypeKind == TypeKind.Interface && ImplementsInterface(type, candidate))
        {
            return true;
        }

        if (type is ITypeParameterSymbol parameter && parameter.ConstraintTypes.Any(constraint => DerivesFrom(constraint, candidate, baseTypesOnly)))
        {
            return true;
        }

        for (ITypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, candidate))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ImplementsInterface(ITypeSymbol type, ITypeSymbol candidate)
    {
        bool unconstructed = SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, candidate);
        return type.AllInterfaces.Any(implemented =>
            SymbolEqualityComparer.Default.Equals(unconstructed ? implemented.OriginalDefinition : implemented, candidate));
    }

    private static bool IsNullableValueType(ITypeSymbol type) =>
        type.IsValueType && type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
}
