// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Denice.Analyzers;

/// <summary>
/// What is located (Tim: a service is anything we locate), read from a registration: each
/// <c>Registrar.Shared&lt;T&gt;(...)</c> and <c>Registrar.Each&lt;T&gt;(...)</c> call locates its <c>T</c>; when the call's
/// factory makes its result directly with <c>new X(...)</c>, that object is the service, so <c>X</c> is a located
/// implementation. A factory of any other shape (it gets another service, returns a maker lambda, calls a method, chooses
/// between results) locates only <c>T</c>. This is the one place that decides it: the build's located-types pass
/// (eng/located-types) applies it to every project of the solution and writes the names into the binary categories file
/// (<see cref="NameOf"/> spells them), and the service rules read them back from there (<see cref="ServiceType"/>).
/// </summary>
internal static class LocatedRegistrations
{
    private const string SharedMethodName = "Shared";

    private const string EachMethodName = "Each";

    /// <summary>
    /// Gets a value indicating whether <paramref name="node"/> may be a <c>Shared</c> or <c>Each</c> registration call,
    /// by syntax alone: the cheap filter before the semantic check in <see cref="Read"/>.
    /// </summary>
    /// <param name="node">The syntax node to test.</param>
    /// <returns><see langword="true"/> when the node is a one-argument call to a method named <c>Shared</c> or <c>Each</c>.</returns>
    internal static bool IsCandidate(SyntaxNode node)
    {
        return node is InvocationExpressionSyntax { ArgumentList.Arguments.Count: 1 } invocation
            && CalledName(invocation.Expression) is SharedMethodName or EachMethodName;
    }

    /// <summary>
    /// Reads every registration in <paramref name="tree"/>.
    /// </summary>
    /// <param name="tree">The syntax tree to read.</param>
    /// <param name="model">The semantic model of the tree.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The registrations, in source order.</returns>
    internal static IEnumerable<LocatedRegistration> In(SyntaxTree tree, SemanticModel model, CancellationToken cancellationToken)
    {
        foreach (SyntaxNode node in tree.GetRoot(cancellationToken).DescendantNodes())
        {
            if (IsCandidate(node) && Read((InvocationExpressionSyntax)node, model, cancellationToken) is { } registration)
            {
                yield return registration;
            }
        }
    }

    /// <summary>
    /// Reads one candidate call: what it locates, and the class its factory makes with <c>new</c>, if it does. A call that
    /// is not <c>Denice.Composition.Registrar</c>'s <c>Shared</c> or <c>Each</c> gives <see langword="null"/>.
    /// </summary>
    /// <param name="invocation">The candidate call.</param>
    /// <param name="model">The semantic model of the call's syntax tree.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The registration, or <see langword="null"/>.</returns>
    internal static LocatedRegistration? Read(InvocationExpressionSyntax invocation, SemanticModel model, CancellationToken cancellationToken)
    {
        if (model.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol { TypeArguments.Length: 1 } method
            || method.Name is not (SharedMethodName or EachMethodName)
            || !WellKnownType.Is(method.ContainingType, KnownNamespaces.DeniceComposition, RegisterMethod.RegistrarTypeName))
        {
            return null;
        }

        ExpressionSyntax factory = invocation.ArgumentList.Arguments[0].Expression;
        ExpressionSyntax? result = Result(factory);
        return result is ObjectCreationExpressionSyntax or ImplicitObjectCreationExpressionSyntax
            && model.GetTypeInfo(result, cancellationToken).Type is { } made
            ? new LocatedRegistration(method.TypeArguments[0], made, null, invocation.GetLocation())
            : new LocatedRegistration(method.TypeArguments[0], null, Describe(factory, result), invocation.GetLocation());
    }

    /// <summary>
    /// Gets the name a located type is written under in the binary categories file: its CLR metadata name
    /// (<c>Namespace.Outer+Inner`1</c>), the name <see cref="Compilation.GetTypesByMetadataName"/> finds it by. A constructed
    /// generic type is named by its definition.
    /// </summary>
    /// <param name="type">The located type.</param>
    /// <param name="whyNot">Why the type has no such name, when it has none.</param>
    /// <returns>The name, or <see langword="null"/> for a type parameter, a type that does not resolve, or a type that is
    /// not a named type.</returns>
    internal static string? NameOf(ITypeSymbol type, out string? whyNot)
    {
        whyNot = type switch
        {
            ITypeParameterSymbol => "is a type parameter",
            INamedTypeSymbol { TypeKind: TypeKind.Error } => "does not resolve",
            INamedTypeSymbol => null,
            _ => "is not a named type",
        };

        return whyNot is null ? MetadataName(((INamedTypeSymbol)type).OriginalDefinition) : null;
    }

    private static string MetadataName(INamedTypeSymbol type)
    {
        if (type.ContainingType is { } outer)
        {
            return MetadataName(outer) + "+" + type.MetadataName;
        }

        return type.ContainingNamespace is { IsGlobalNamespace: false } ns
            ? ns.ToDisplayString() + "." + type.MetadataName
            : type.MetadataName;
    }

    // What the factory gives instead of a new expression: its result's syntax kind, or what the factory itself is.
    private static string Describe(ExpressionSyntax factory, ExpressionSyntax? result) => (result, factory) switch
    {
        ({ } expression, _) => $"the factory's result is {expression.Kind()}",
        (null, LambdaExpressionSyntax) => "the factory has a block body",
        _ => $"the factory is {factory.Kind()}",
    };

    // The name of the called method, through a member access (r.Shared<T>) or a conditional access (r?.Shared<T>).
    private static string? CalledName(ExpressionSyntax expression) => expression switch
    {
        MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
        MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
        _ => null,
    };

    // The expression a lambda factory returns as its result, its parentheses removed; null for a block body or a factory
    // that is not a lambda (a method group, a stored delegate).
    private static ExpressionSyntax? Result(ExpressionSyntax factory) =>
        factory is LambdaExpressionSyntax { ExpressionBody: { } expression } ? Unparenthesized(expression) : null;

    private static ExpressionSyntax Unparenthesized(ExpressionSyntax expression) =>
        expression is ParenthesizedExpressionSyntax parenthesized ? Unparenthesized(parenthesized.Expression) : expression;
}
