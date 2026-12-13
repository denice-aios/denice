// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Denice.Analyzers;

/// <summary>
/// What an assembly locates (Tim: a service is anything we locate), read from its registrations: each
/// <c>Registrar.Shared&lt;T&gt;(...)</c> and <c>Registrar.Each&lt;T&gt;(...)</c> call locates its <c>T</c>, published as
/// <c>[assembly: Denice.Composition.Located(typeof(T))]</c>; when the call's factory makes its result directly with
/// <c>new X(...)</c>, that object is the service, and <c>X</c> is published as
/// <c>[assembly: Denice.Composition.LocatedImplementation(typeof(X))]</c>. A factory of any other shape (it gets another
/// service, returns a maker lambda, calls a method, chooses between results) publishes no implementation, and a type that
/// cannot be named in an assembly attribute (a type parameter, a private or protected nested type, a file-local type) is
/// not published; each of these leaves a comment line in the generated file saying so. This is the one place that decides
/// what is located; <see cref="LocatedGenerator"/> writes its lines and <see cref="Published"/> reads the attributes back,
/// from the compilation and every assembly it references, for the service rules (<see cref="ServiceType"/>).
/// </summary>
internal static class LocatedRegistrations
{
    /// <summary>The attribute that publishes a located type, by its name in <c>Denice.Composition</c>.</summary>
    internal const string LocatedAttributeName = "LocatedAttribute";

    /// <summary>The attribute that publishes the class a factory makes with <c>new</c>, by its name in <c>Denice.Composition</c>.</summary>
    internal const string LocatedImplementationAttributeName = "LocatedImplementationAttribute";

    private const string SharedMethodName = "Shared";

    private const string EachMethodName = "Each";

    /// <summary>
    /// Gets a value indicating whether <paramref name="node"/> may be a <c>Shared</c> or <c>Each</c> registration call,
    /// by syntax alone: the cheap filter before the semantic check in <see cref="Lines"/>.
    /// </summary>
    /// <param name="node">The syntax node to test.</param>
    /// <param name="cancellationToken">Cancels the test.</param>
    /// <returns><see langword="true"/> when the node is a call to a method named <c>Shared</c> or <c>Each</c>.</returns>
    internal static bool IsCandidate(SyntaxNode node, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return node is InvocationExpressionSyntax { ArgumentList.Arguments.Count: 1 } invocation
            && CalledName(invocation.Expression) is SharedMethodName or EachMethodName;
    }

    /// <summary>
    /// Gets the generated-file lines for one candidate call: the attribute lines for what it locates, and a comment line
    /// for each thing it could not publish. A call that is not <c>Denice.Composition.Registrar</c>'s <c>Shared</c> or
    /// <c>Each</c> gives no lines.
    /// </summary>
    /// <param name="invocation">The candidate call.</param>
    /// <param name="model">The semantic model of the call's syntax tree.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The lines, in the order they are found.</returns>
    internal static ImmutableArray<string> Lines(InvocationExpressionSyntax invocation, SemanticModel model, CancellationToken cancellationToken)
    {
        if (model.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol { TypeArguments.Length: 1 } method
            || method.Name is not (SharedMethodName or EachMethodName)
            || !WellKnownType.Is(method.ContainingType, KnownNamespaces.DeniceComposition, RegisterMethod.RegistrarTypeName))
        {
            return ImmutableArray<string>.Empty;
        }

        ITypeSymbol located = method.TypeArguments[0];
        ImmutableArray<string>.Builder lines = ImmutableArray.CreateBuilder<string>();
        lines.Add(Line(LocatedAttributeName, located));

        ExpressionSyntax factory = invocation.ArgumentList.Arguments[0].Expression;
        ExpressionSyntax? result = Result(factory);
        if (result is ObjectCreationExpressionSyntax or ImplicitObjectCreationExpressionSyntax
            && model.GetTypeInfo(result, cancellationToken).Type is { } made)
        {
            lines.Add(Line(LocatedImplementationAttributeName, made));
        }
        else
        {
            lines.Add($"// No {LocatedImplementationAttributeName} for {Show(located)}: {Describe(factory, result)}, not a new expression.");
        }

        return lines.ToImmutable();
    }

    /// <summary>
    /// Gets every type <paramref name="compilation"/>'s own assembly and every assembly it references publish as located
    /// (<c>Located</c> or <c>LocatedImplementation</c>), as read back from their assembly attributes. The compilation's own
    /// attributes include the ones <see cref="LocatedGenerator"/> wrote for it.
    /// </summary>
    /// <param name="compilation">The compilation under analysis.</param>
    /// <returns>The located types.</returns>
    internal static ImmutableHashSet<ITypeSymbol> Published(Compilation compilation)
    {
        ImmutableHashSet<ITypeSymbol>.Builder types = ImmutableHashSet.CreateBuilder<ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (IAssemblySymbol assembly in compilation.SourceModule.ReferencedAssemblySymbols.Prepend(compilation.Assembly))
        {
            foreach (AttributeData attribute in assembly.GetAttributes())
            {
                if (IsPublishing(attribute.AttributeClass)
                    && attribute.ConstructorArguments.Length == 1
                    && attribute.ConstructorArguments[0].Value is ITypeSymbol type)
                {
                    types.Add(type);
                }
            }
        }

        return types.ToImmutable();
    }

    /// <summary>
    /// Gets the fully qualified form of an attribute in the lookup's namespace, as the generated file writes it.
    /// </summary>
    /// <param name="attributeName">The attribute's name.</param>
    /// <returns>The <c>global::</c>-qualified name.</returns>
    internal static string Qualified(string attributeName) => $"global::{KnownNamespaces.DeniceComposition}.{attributeName}";

    private static bool IsPublishing(INamedTypeSymbol? attribute) =>
        WellKnownType.Is(attribute, KnownNamespaces.DeniceComposition, LocatedAttributeName)
        || WellKnownType.Is(attribute, KnownNamespaces.DeniceComposition, LocatedImplementationAttributeName);

    private static string Line(string attributeName, ITypeSymbol type)
    {
        string? whyNot = WhyNotWritable(type);
        return whyNot is null
            ? $"[assembly: {Qualified(attributeName)}(typeof({Show(type)}))]"
            : $"// Not published as {attributeName}: {Show(type)} {whyNot}.";
    }

    private static string Show(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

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

    // Why the type cannot be named in an assembly attribute's typeof, or null when it can.
    private static string? WhyNotWritable(ITypeSymbol type)
    {
        switch (type)
        {
            case ITypeParameterSymbol:
                return "is a type parameter";
            case IArrayTypeSymbol array:
                return WhyNotWritable(array.ElementType);
            case INamedTypeSymbol { TypeKind: TypeKind.Error }:
                return "does not resolve";
            case INamedTypeSymbol named:
                return WhyNotWritable(named);
            default:
                return "is not a named type";
        }
    }

    private static string? WhyNotWritable(INamedTypeSymbol type)
    {
        if (type.IsFileLocal)
        {
            return "is file-local";
        }

        for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType)
        {
            if (current.DeclaredAccessibility is Accessibility.Private or Accessibility.Protected or Accessibility.ProtectedAndInternal)
            {
                return $"is inside {current.Name}, whose accessibility is {current.DeclaredAccessibility}";
            }
        }

        IEnumerable<ITypeSymbol> arguments = type.ContainingType is null
            ? type.TypeArguments
            : type.TypeArguments.Concat(ContainingTypeArguments(type.ContainingType));
        return arguments.Select(WhyNotWritable).FirstOrDefault(reason => reason is not null);
    }

    private static IEnumerable<ITypeSymbol> ContainingTypeArguments(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType)
        {
            foreach (ITypeSymbol argument in current.TypeArguments)
            {
                yield return argument;
            }
        }
    }
}
