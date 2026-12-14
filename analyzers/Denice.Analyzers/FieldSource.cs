// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// Why DN0110 takes a field to be owned by its type: the type assigned it an object it created (CA2213 and CA1001's
/// reason; for CA2213 also a <c>Stream</c>, <c>TextReader</c>, <c>TextWriter</c> or <c>IResourceReader</c> constructor
/// parameter), or an <c>[Owned]</c> parameter's object.
/// </summary>
internal sealed class FieldSource
{
    private FieldSource(IParameterSymbol? ownedParameter) => OwnedParameter = ownedParameter;

    /// <summary>Gets the source of a field the type assigned an object it created.</summary>
    public static FieldSource Created { get; } = new(null);

    /// <summary>Gets the <c>[Owned]</c> parameter the field's object came from, or null when the type created it.</summary>
    public IParameterSymbol? OwnedParameter { get; }

    /// <summary>Returns the source of a field assigned an <c>[Owned]</c> parameter's object.</summary>
    /// <param name="parameter">The parameter.</param>
    /// <returns>The source.</returns>
    public static FieldSource From(IParameterSymbol parameter) => new(parameter);

    /// <summary>Returns the source to report when a field is owned for both reasons: a creation is reported as CA2213
    /// and CA1001 report it.</summary>
    /// <param name="other">The other source.</param>
    /// <returns>The source to keep.</returns>
    public FieldSource Merge(FieldSource other) => OwnedParameter is null ? this : other;
}
