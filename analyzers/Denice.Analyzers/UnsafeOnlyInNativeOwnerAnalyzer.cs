// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// DN0105 (core-layering design §3, Tim: "Yes, bottle them up using best practices"): unsafe code lives only inside a
/// native owner class the <see cref="NativeOwners"/> table names, compiled into a <c>*.Native</c> assembly. Reported
/// anywhere else: an <c>unsafe</c> modifier or block, a pointer or function-pointer type, a <c>fixed</c> statement, and an
/// address-of expression. <c>AllowUnsafeBlocks</c> cannot be confined further, because the LibraryImport generator needs it
/// wherever imports are declared; this rule is the real confinement. Generated code (the LibraryImport stubs) is not
/// analyzed. The rule applies in every assembly.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UnsafeOnlyInNativeOwnerAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0105";

    private const string Category = "Denice.Architecture";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Unsafe code must live only in a native owner class in a *.Native assembly",
        messageFormat: "Unsafe code '{0}' is outside a native owner class in a *.Native assembly; move it into the owner of its native library and expose a safe surface",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "An unsafe modifier or block, a pointer or function-pointer type, a fixed statement, or an address-of expression is allowed only inside a class the native owner table names as a native library's owner, compiled into a *.Native assembly, outside its GPU and media code (the <OS>.Native.Hardware namespaces, which stay free of pointer code as they were before the hardware assemblies merged into the native ones). The owner hands out a safe surface (spans, SafeHandles, typed methods), so every other class stays free of pointers. Generated LibraryImport code is not analyzed.");

    private static readonly ImmutableArray<DiagnosticDescriptor> SupportedRules = ImmutableArray.Create(Rule);

    // The per-OS GPU and media namespaces inside the native assemblies.
    private static readonly ImmutableArray<string> HardwareNamespaces = ImmutableArray.Create(
        CrossPlatformBoundary.MacOsHardwareNamespace,
        CrossPlatformBoundary.LinuxHardwareNamespace,
        CrossPlatformBoundary.WindowsHardwareNamespace);

    // The constructs that are unsafe wherever they are written.
    private static readonly ImmutableArray<SyntaxKind> UnsafeConstructs = ImmutableArray.Create(
        SyntaxKind.UnsafeStatement,
        SyntaxKind.PointerType,
        SyntaxKind.FunctionPointerType,
        SyntaxKind.FixedStatement,
        SyntaxKind.AddressOfExpression);

    // Every declaration that can carry the unsafe modifier.
    private static readonly ImmutableArray<SyntaxKind> ModifiedDeclarations = ImmutableArray.Create(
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

    private readonly NativeOwnerTable table;

    /// <summary>Initializes a new instance of the <see cref="UnsafeOnlyInNativeOwnerAnalyzer"/> class over the production
    /// native owner table.</summary>
    public UnsafeOnlyInNativeOwnerAnalyzer()
        : this(NativeOwners.Table)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="UnsafeOnlyInNativeOwnerAnalyzer"/> class over
    /// <paramref name="table"/>, so the rule can be exercised against a fixture table.</summary>
    /// <param name="table">The native owner table.</param>
    internal UnsafeOnlyInNativeOwnerAnalyzer(NativeOwnerTable table)
    {
        this.table = table;
    }

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => SupportedRules;

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(OnCompilationStart);
    }

    private static Location ModifierLocation(SyntaxTokenList modifiers)
    {
        int unsafeModifier = modifiers.IndexOf(SyntaxKind.UnsafeKeyword);
        return unsafeModifier < 0 ? Location.None : modifiers[unsafeModifier].GetLocation();
    }

    private static void Report(SyntaxNodeAnalysisContext context, Location location, SyntaxKind construct)
    {
        context.ReportDiagnostic(Diagnostic.Create(Rule, location, construct.ToString()));
    }

    // The GPU and media owners that came from the per-OS hardware assemblies stay free of pointer code, as they were
    // before those assemblies merged into the native ones.
    private static bool IsInHardwareNamespace(INamedTypeSymbol owner)
    {
        string ns = owner.ContainingNamespace.ToDisplayString();
        return HardwareNamespaces.Any(hardware =>
            string.Equals(ns, hardware, StringComparison.Ordinal) || ns.StartsWith(hardware + ".", StringComparison.Ordinal));
    }

    private void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        bool nativeAssembly = CrossPlatformBoundary.IsNativeAssembly(context.Compilation.AssemblyName);
        context.RegisterSyntaxNodeAction(node => AnalyzeConstruct(node, nativeAssembly), UnsafeConstructs);
        context.RegisterSyntaxNodeAction(node => AnalyzeModifier(node, nativeAssembly), ModifiedDeclarations);
    }

    private void AnalyzeConstruct(SyntaxNodeAnalysisContext context, bool nativeAssembly)
    {
        if (!IsNativeOwner(context, nativeAssembly))
        {
            Report(context, context.Node.GetLocation(), context.Node.Kind());
        }
    }

    private void AnalyzeModifier(SyntaxNodeAnalysisContext context, bool nativeAssembly)
    {
        SyntaxTokenList modifiers = context.Node switch
        {
            MemberDeclarationSyntax member => member.Modifiers,
            LocalFunctionStatementSyntax local => local.Modifiers,
            _ => default,
        };

        Location location = ModifierLocation(modifiers);
        if (location != Location.None && !IsNativeOwner(context, nativeAssembly))
        {
            Report(context, location, SyntaxKind.UnsafeKeyword);
        }
    }

    private bool IsNativeOwner(SyntaxNodeAnalysisContext context, bool nativeAssembly) =>
        nativeAssembly
            && context.ContainingSymbol is { } containingSymbol
            && OwnerClass.EnclosingType(containingSymbol) is { } owner
            && !IsInHardwareNamespace(owner)
            && table.IsAnyOwner(context.Compilation, owner);
}
