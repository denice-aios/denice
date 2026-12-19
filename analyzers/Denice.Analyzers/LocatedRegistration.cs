// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// One <c>Registrar.Shared&lt;T&gt;</c> or <c>Registrar.Each&lt;T&gt;</c> call, as <see cref="LocatedRegistrations"/>
/// reads it: the type it locates, and the class its factory makes with <c>new</c>, or why there is none.
/// </summary>
internal sealed class LocatedRegistration
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LocatedRegistration"/> class.
    /// </summary>
    /// <param name="located">The <c>T</c> of the call.</param>
    /// <param name="implementation">The class the factory makes with <c>new</c>, or <see langword="null"/>.</param>
    /// <param name="noImplementation">Why the factory makes no class with <c>new</c>, when it does not.</param>
    /// <param name="site">Where the call is written.</param>
    /// <param name="isShared">Whether the call is <c>Shared</c>: the service is made once for its layer.</param>
    internal LocatedRegistration(ITypeSymbol located, ITypeSymbol? implementation, string? noImplementation, Location site, bool isShared = false)
    {
        IsShared = isShared;
        Site = site;
        Located = located;
        Implementation = implementation;
        NoImplementation = noImplementation;
    }

    /// <summary>Gets a value indicating whether the call is <c>Shared</c>: the service is made once for its layer.</summary>
    internal bool IsShared { get; }

    /// <summary>Gets where the call is written.</summary>
    internal Location Site { get; }

    /// <summary>Gets the type the call locates.</summary>
    internal ITypeSymbol Located { get; }

    /// <summary>Gets the class the factory makes with <c>new</c> as its result, or <see langword="null"/>.</summary>
    internal ITypeSymbol? Implementation { get; }

    /// <summary>Gets why the factory makes no class with <c>new</c>, or <see langword="null"/> when it does.</summary>
    internal string? NoImplementation { get; }
}
