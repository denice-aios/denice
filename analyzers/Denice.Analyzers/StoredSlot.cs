// Copyright (c) Denice.ai. All rights reserved.

using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Denice.Analyzers;

/// <summary>
/// One place a type keeps a value past a method, as the Resource rule (DN0111) and the borrow rule (DN0112) read it: a
/// declared field, the field behind an auto-property or a positional record property, or a primary-constructor parameter
/// a member captures.
/// </summary>
internal sealed class StoredSlot
{
    private StoredSlot(ISymbol symbol, INamedTypeSymbol holder, ITypeSymbol type, ISymbol marked, bool isStatic)
    {
        Symbol = symbol;
        Holder = holder;
        Type = type;
        Marked = marked;
        IsStatic = isStatic;
    }

    /// <summary>Gets the field, or the captured parameter.</summary>
    public ISymbol Symbol { get; }

    /// <summary>Gets the type that keeps the value.</summary>
    public INamedTypeSymbol Holder { get; }

    /// <summary>Gets the type of the kept value.</summary>
    public ITypeSymbol Type { get; }

    /// <summary>Gets a value indicating whether the slot is static.</summary>
    public bool IsStatic { get; }

    /// <summary>Gets the name the reports use: the property's name for an auto-property, else the field's or parameter's.</summary>
    public string Name => Marked.Name;

    /// <summary>Gets where the reports point: the declared field, property or parameter.</summary>
    public Location? Location => Marked.Locations.FirstOrDefault(location => location.IsInSource);

    /// <summary>Gets the symbol a <c>[Borrowed]</c> mark is read from: the field, its property, or the parameter (a captured
    /// primary-constructor parameter, or the parameter that declares a positional record property).</summary>
    public ISymbol Marked { get; }

    /// <summary>Returns the slot of a field declared in source, or of the auto-property it backs.</summary>
    /// <param name="field">The field.</param>
    /// <returns>The slot, or null for a constant or a field not declared in source.</returns>
    public static StoredSlot? Of(IFieldSymbol field)
    {
        field = field.OriginalDefinition;
        ISymbol marked = field.AssociatedSymbol is IPropertySymbol property && PositionalParameterOf(property) is { } parameter
            ? parameter
            : field.AssociatedSymbol ?? field;
        if (field.IsConst || !marked.Locations.Any(location => location.IsInSource))
        {
            return null;
        }

        return new StoredSlot(field, field.ContainingType, field.Type, marked, field.IsStatic);
    }

    /// <summary>Returns the slot of a property's backing field, when the property is an auto-property.</summary>
    /// <param name="property">The property.</param>
    /// <returns>The slot, or null when the property has no backing field.</returns>
    public static StoredSlot? Of(IPropertySymbol property) =>
        property.OriginalDefinition.ContainingType.GetMembers().OfType<IFieldSymbol>()
            .FirstOrDefault(field => SymbolEqualityComparer.Default.Equals(field.AssociatedSymbol, property.OriginalDefinition)) is { } backing
            ? Of(backing)
            : null;

    /// <summary>Returns the slot of a primary-constructor parameter that a member of its type captures.</summary>
    /// <param name="parameter">The parameter.</param>
    /// <returns>The slot.</returns>
    public static StoredSlot Captured(IParameterSymbol parameter) =>
        new(parameter, parameter.ContainingType.OriginalDefinition, parameter.Type, parameter, isStatic: false);

    /// <summary>Returns the positional record parameter a property is declared by, when it is a positional property.</summary>
    /// <param name="property">The property.</param>
    /// <returns>The parameter, or null.</returns>
    public static IParameterSymbol? PositionalParameterOf(IPropertySymbol property) =>
        property.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax() is ParameterSyntax)
            ? property.ContainingType.InstanceConstructors
                .SelectMany(constructor => constructor.Parameters)
                .FirstOrDefault(parameter => IsPrimaryConstructorParameter(parameter) && string.Equals(parameter.Name, property.Name, System.StringComparison.Ordinal))
            : null;

    /// <summary>Returns whether a parameter belongs to its type's primary constructor.</summary>
    /// <param name="parameter">The parameter.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public static bool IsPrimaryConstructorParameter(IParameterSymbol parameter) =>
        parameter.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.Constructor } constructor
        && constructor.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax() is TypeDeclarationSyntax);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is StoredSlot other && SymbolEqualityComparer.Default.Equals(Symbol, other.Symbol);

    /// <inheritdoc />
    public override int GetHashCode() => SymbolEqualityComparer.Default.GetHashCode(Symbol);
}
