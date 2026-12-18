// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Denice.Analyzers;

/// <summary>
/// The one reading of what unsafe code is, shared by the rule that confines it to a native owner class
/// (<see cref="UnsafeOnlyInNativeOwnerAnalyzer"/>, DN0105) and the rule that keeps all native code in a <c>*.Native</c>
/// assembly (<see cref="NativeCodeOnlyInNativeAssemblyAnalyzer"/>, DN0116): an <c>unsafe</c> modifier or block, a pointer
/// or function-pointer type, a <c>fixed</c> statement, and an address-of expression.
/// </summary>
internal static class UnsafeSyntax
{
    /// <summary>Gets the constructs that are unsafe wherever they are written.</summary>
    internal static ImmutableArray<SyntaxKind> Constructs { get; } = ImmutableArray.Create(
        SyntaxKind.UnsafeStatement,
        SyntaxKind.PointerType,
        SyntaxKind.FunctionPointerType,
        SyntaxKind.FixedStatement,
        SyntaxKind.AddressOfExpression);

    /// <summary>Gets every declaration that can carry the <c>unsafe</c> modifier.</summary>
    internal static ImmutableArray<SyntaxKind> ModifiedDeclarations { get; } = ImmutableArray.Create(
        SyntaxKind.ClassDeclaration,
        SyntaxKind.StructDeclaration,
        SyntaxKind.RecordDeclaration,
        SyntaxKind.RecordStructDeclaration,
        SyntaxKind.InterfaceDeclaration,
        SyntaxKind.DelegateDeclaration,
        SyntaxKind.MethodDeclaration,
        SyntaxKind.ConstructorDeclaration,
        SyntaxKind.DestructorDeclaration,
        SyntaxKind.OperatorDeclaration,
        SyntaxKind.ConversionOperatorDeclaration,
        SyntaxKind.PropertyDeclaration,
        SyntaxKind.IndexerDeclaration,
        SyntaxKind.EventDeclaration,
        SyntaxKind.FieldDeclaration,
        SyntaxKind.EventFieldDeclaration,
        SyntaxKind.LocalFunctionStatement);

    /// <summary>Finds the <c>unsafe</c> modifier of one of the <see cref="ModifiedDeclarations"/>.</summary>
    /// <param name="declaration">The declaration.</param>
    /// <returns>The modifier's location, or <see cref="Location.None"/> when the declaration is not marked unsafe.</returns>
    internal static Location UnsafeModifier(SyntaxNode declaration)
    {
        SyntaxTokenList modifiers = declaration switch
        {
            MemberDeclarationSyntax member => member.Modifiers,
            LocalFunctionStatementSyntax local => local.Modifiers,
            _ => default,
        };

        int unsafeModifier = modifiers.IndexOf(SyntaxKind.UnsafeKeyword);
        return unsafeModifier < 0 ? Location.None : modifiers[unsafeModifier].GetLocation();
    }
}
