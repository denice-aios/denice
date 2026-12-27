// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Denice.Analyzers;

/// <summary>
/// What is located (Tim: a service is anything we locate), read from a registration: each
/// <c>Registrar.Shared&lt;T&gt;(...)</c>, <c>Registrar.Each&lt;T&gt;(...)</c> and <c>Registrar.Add&lt;T&gt;(...)</c> call
/// locates its <c>T</c>. When a <c>Shared</c> or <c>Each</c> factory makes its result directly with <c>new X(...)</c>, or
/// the item given to <c>Add</c> is made with <c>new X(...)</c>, that object is the service, so <c>X</c> is a located
/// implementation. A factory or item of any other shape (it gets another service, returns a maker lambda, calls a method,
/// chooses between results, names an existing object) locates only <c>T</c>. Registrations are written only in files named
/// <c>Registration.cs</c> or <c>PlatformServices.cs</c> (<see cref="IsRegistrationFile"/>), and only those files are read.
/// This is the one place that decides it: the build's located-types pass (eng/located-types) applies it to every project of
/// the solution and writes the names into the binary categories file (<see cref="NameOf"/> spells them), the service rules
/// read them back from there (<see cref="ServiceType"/>), and DN0107 keeps production's registrations in those files.
/// </summary>
internal static class LocatedRegistrations
{
    private const string SharedMethodName = "Shared";

    private const string EachMethodName = "Each";

    private const string AddMethodName = "Add";

    private static readonly string[] RegistrationFileNames = { "Registration.cs", "PlatformServices.cs" };

    private static readonly char[] PathSeparators = { '/', '\\' };

    /// <summary>
    /// Gets a value indicating whether <paramref name="path"/> names a file registrations are written in: one named
    /// <c>Registration.cs</c> or <c>PlatformServices.cs</c>, in any folder.
    /// </summary>
    /// <param name="path">The source file's path, as the compilation or project gives it.</param>
    /// <returns><see langword="true"/> for a registration file.</returns>
    internal static bool IsRegistrationFile(string? path)
    {
        return path is not null
            && Array.Exists(RegistrationFileNames, file => string.Equals(FileNameOf(path), file, StringComparison.Ordinal));
    }

    /// <summary>
    /// Gets a value indicating whether the registrations of <paramref name="compilation"/> can be read: its
    /// <c>Denice.Composition.Registrar</c> resolves. A project whose references did not resolve (one that was not
    /// restored) has no registrar, so no call in it reads as a registration, and what it locates is unknown, not none.
    /// </summary>
    /// <param name="compilation">The project's compilation.</param>
    /// <returns><see langword="true"/> when the registrar resolves.</returns>
    internal static bool CanRead(Compilation compilation)
    {
        return compilation.GetTypeByMetadataName(KnownNamespaces.DeniceComposition + "." + RegisterMethod.RegistrarTypeName) is not null;
    }

    /// <summary>
    /// Gets the file name at the end of <paramref name="path"/>, with either separator.
    /// </summary>
    /// <param name="path">The source file's path.</param>
    /// <returns>The file name.</returns>
    internal static string FileNameOf(string path) => path.Substring(path.LastIndexOfAny(PathSeparators) + 1);

    /// <summary>
    /// Gets a value indicating whether <paramref name="node"/> may be a <c>Shared</c>, <c>Each</c> or <c>Add</c>
    /// registration call, by syntax alone: the cheap filter before the semantic check in <see cref="Read"/>.
    /// </summary>
    /// <param name="node">The syntax node to test.</param>
    /// <returns><see langword="true"/> when the node is a one-argument call to a method named <c>Shared</c>, <c>Each</c>
    /// or <c>Add</c>.</returns>
    internal static bool IsCandidate(SyntaxNode node)
    {
        return node is InvocationExpressionSyntax { ArgumentList.Arguments.Count: 1 } invocation
            && CalledName(invocation.Expression) is SharedMethodName or EachMethodName or AddMethodName or RegisterMethod.Name;
    }

    /// <summary>
    /// Reads every call in <paramref name="tree"/> of another <c>Register</c> method (<see cref="RegisterMethod.Is"/>):
    /// the assembly whose registrations the call runs. The located-types pass follows these calls from the composition
    /// root (<see cref="StartsIn"/>), so a binary's registrations count on an OS only when its <c>Register</c> is reached.
    /// </summary>
    /// <param name="tree">The syntax tree to read.</param>
    /// <param name="model">The semantic model of the tree.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>Each call's site and the called method's assembly name, in source order.</returns>
    internal static IEnumerable<(Location Site, string Assembly)> RegisterCallsIn(SyntaxTree tree, SemanticModel model, CancellationToken cancellationToken)
    {
        foreach (SyntaxNode node in tree.GetRoot(cancellationToken).DescendantNodes())
        {
            if (IsCandidate(node) && model.GetSymbolInfo(node, cancellationToken).Symbol is IMethodSymbol method && RegisterMethod.Is(method))
            {
                yield return (node.GetLocation(), method.ContainingAssembly.Name);
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether <paramref name="text"/> may start the service lookup: it names
    /// <c>ServiceLookup.Start</c> or <c>ServiceLookup.Run</c> (<see cref="LookupMembers.NamesStart"/>). Only such a file is
    /// bound to find the call (<see cref="StartsIn"/>).
    /// </summary>
    /// <param name="text">A source file's text.</param>
    /// <returns><see langword="true"/> when the file names the call.</returns>
    internal static bool MayStart(string text) => LookupMembers.NamesStart(text);

    /// <summary>
    /// Reads every <c>ServiceLookup.Start</c> or <c>ServiceLookup.Run</c> call in <paramref name="tree"/> whose first
    /// argument, the registrations, is a <c>Register</c> method (<see cref="RegisterMethod.Is"/>) as a method group: the
    /// assembly whose registrations are the composition root. A call given anything else (a stored delegate) names no root.
    /// </summary>
    /// <param name="tree">The syntax tree to read.</param>
    /// <param name="model">The semantic model of the tree.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>Each call's site and the started <c>Register</c> method's assembly name, in source order.</returns>
    internal static IEnumerable<(Location Site, string Assembly)> StartsIn(SyntaxTree tree, SemanticModel model, CancellationToken cancellationToken)
    {
        foreach (InvocationExpressionSyntax invocation in tree.GetRoot(cancellationToken).DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (invocation.ArgumentList.Arguments.Count >= 1
                && model.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol start
                && LookupMembers.IsStart(start)
                && model.GetSymbolInfo(invocation.ArgumentList.Arguments[0].Expression, cancellationToken).Symbol is IMethodSymbol root
                && RegisterMethod.Is(root))
            {
                yield return (invocation.GetLocation(), root.ContainingAssembly.Name);
            }
        }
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
    /// Finds every candidate call in <paramref name="tree"/> that does not bind to a method, such as a registration whose
    /// factory names a type the compilation cannot see. Whether such a call is a registration, and what it would locate,
    /// is unknown, so the project's registrations cannot all be read.
    /// </summary>
    /// <param name="tree">The syntax tree to read.</param>
    /// <param name="model">The semantic model of the tree.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>Each such call's location, why it does not bind, and the first compiler error inside it, in source order.</returns>
    internal static IEnumerable<(Location Site, CandidateReason Reason, string? Error)> Unbound(SyntaxTree tree, SemanticModel model, CancellationToken cancellationToken)
    {
        foreach (SyntaxNode node in tree.GetRoot(cancellationToken).DescendantNodes())
        {
            if (IsCandidate(node) && model.GetSymbolInfo(node, cancellationToken) is { Symbol: null } info)
            {
                Diagnostic? error = model.GetDiagnostics(node.Span, cancellationToken).FirstOrDefault(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
                yield return (node.GetLocation(), info.CandidateReason, error is null ? null : $"{error.Id} {error.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}");
            }
        }
    }

    /// <summary>
    /// Reads one candidate call: what it locates, and the class its factory (or, for <c>Add</c>, its item) makes with
    /// <c>new</c>, if it does. A call that is not <c>Denice.Composition.Registrar</c>'s <c>Shared</c>, <c>Each</c> or
    /// <c>Add</c> gives <see langword="null"/>.
    /// </summary>
    /// <param name="invocation">The candidate call.</param>
    /// <param name="model">The semantic model of the call's syntax tree.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The registration, or <see langword="null"/>.</returns>
    internal static LocatedRegistration? Read(InvocationExpressionSyntax invocation, SemanticModel model, CancellationToken cancellationToken)
    {
        if (model.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol { TypeArguments.Length: 1 } method
            || method.Name is not (SharedMethodName or EachMethodName or AddMethodName)
            || !WellKnownType.Is(method.ContainingType, KnownNamespaces.DeniceComposition, RegisterMethod.RegistrarTypeName))
        {
            return null;
        }

        ExpressionSyntax factory = invocation.ArgumentList.Arguments[0].Expression;
        bool isItem = string.Equals(method.Name, AddMethodName, StringComparison.Ordinal);
        ExpressionSyntax? result = isItem ? Unparenthesized(factory) : Result(factory);
        return result is ObjectCreationExpressionSyntax or ImplicitObjectCreationExpressionSyntax
            && model.GetTypeInfo(result, cancellationToken).Type is { } made
            ? new LocatedRegistration(method.TypeArguments[0], made, null, invocation.GetLocation(), method.Name, result)
            : new LocatedRegistration(method.TypeArguments[0], null, Describe(factory, result, isItem), invocation.GetLocation(), method.Name, result);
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

    // What the factory gives instead of a new expression: its result's syntax kind, or what the factory itself is; for
    // Add, what the item is.
    private static string Describe(ExpressionSyntax factory, ExpressionSyntax? result, bool isItem) => (result, factory) switch
    {
        _ when isItem => $"the item is {factory.Kind()}",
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
