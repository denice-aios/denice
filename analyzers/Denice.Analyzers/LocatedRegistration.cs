// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Denice.Analyzers;

/// <summary>
/// One <c>Registrar.Shared&lt;T&gt;</c>, <c>Registrar.Each&lt;T&gt;</c> or <c>Registrar.Add&lt;T&gt;</c> call, as
/// <see cref="LocatedRegistrations"/> reads it: the type it locates, and the class its factory makes with <c>new</c>, or
/// why there is none; also which of the three it is and the expression its factory gives as its result.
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
    /// <param name="form">The registrar method called: <c>Shared</c>, <c>Each</c> or <c>Add</c>.</param>
    /// <param name="result">The factory's result, or <c>Add</c>'s item, without parentheses; <see langword="null"/> for
    /// a factory that is not a lambda with an expression body.</param>
    internal LocatedRegistration(ITypeSymbol located, ITypeSymbol? implementation, string? noImplementation, Location site, string form, ExpressionSyntax? result)
    {
        Site = site;
        Form = form;
        Result = result;
        Located = located;
        Implementation = implementation;
        NoImplementation = noImplementation;
    }

    /// <summary>Gets a value indicating whether the call is <c>Shared</c>: the service is made once for its layer.</summary>
    internal bool IsShared => string.Equals(Form, "Shared", System.StringComparison.Ordinal);

    /// <summary>Gets where the call is written.</summary>
    internal Location Site { get; }

    /// <summary>Gets the registrar method called: <c>Shared</c>, <c>Each</c> or <c>Add</c>.</summary>
    internal string Form { get; }

    /// <summary>
    /// Gets the factory's result, or <c>Add</c>'s item, without parentheses: <see langword="null"/> for a factory that is
    /// not a lambda with an expression body (a block body, a method group, a stored delegate).
    /// </summary>
    internal ExpressionSyntax? Result { get; }

    /// <summary>Gets the type the call locates.</summary>
    internal ITypeSymbol Located { get; }

    /// <summary>Gets the class the factory makes with <c>new</c> as its result, or <see langword="null"/>.</summary>
    internal ITypeSymbol? Implementation { get; }

    /// <summary>Gets why the factory makes no class with <c>new</c>, or <see langword="null"/> when it does.</summary>
    internal string? NoImplementation { get; }
}
