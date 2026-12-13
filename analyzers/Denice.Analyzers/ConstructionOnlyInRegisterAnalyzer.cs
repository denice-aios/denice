// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// The construction rule (Tim, 2026-12-02 ~9 PM, "keep-old-loosened"): a service class (a located class or struct,
/// <see cref="ServiceType.IsServiceClass"/>) is made only inside its own assembly's
/// <c>Register</c> method (<see cref="RegisterMethod"/>), lambdas included, and its constructors are <c>internal</c> or
/// <c>private</c>, never <c>public</c> or <c>protected</c>. Every copy of a service then comes from the lookup, so a test's
/// fake reaches every class that asks for it. A test assembly may make a class directly with what it needs.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ConstructionOnlyInRegisterAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0045";

    private const string Category = "Denice.Architecture";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "A service is made only in its assembly's Register method",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A located class or struct (one registered through Registrar.Shared or Registrar.Each, or made with new by such a registration's factory, in any project of the solution) is a service: it is made only inside its own assembly's Register method (a static Register(Registrar) method, lambdas included), and its constructors are internal or private, never public or protected. Code anywhere else calls ServiceLookup.Get for it.");

    private static readonly ImmutableArray<DiagnosticDescriptor> SupportedRules = ImmutableArray.Create(Rule);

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

    /// <summary>
    /// Gets a value indicating whether a construction in <paramref name="containingSymbol"/> of <paramref name="made"/> is
    /// outside the made type's own assembly's <c>Register</c> method.
    /// </summary>
    /// <param name="made">The type being constructed.</param>
    /// <param name="containingSymbol">The symbol the construction is written in.</param>
    /// <returns><see langword="true"/> when the construction is outside that <c>Register</c> method.</returns>
    internal static bool IsOutsideRegister(INamedTypeSymbol made, ISymbol? containingSymbol) =>
        !RegisterMethod.InsideOf(containingSymbol, made.ContainingAssembly);

    private static void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        if (TestAssembly.IsTestSystemAssembly(context.Compilation))
        {
            return;
        }

        ServiceType services = ServiceType.Of(context.Compilation, context.Options, context.CancellationToken);
        context.RegisterOperationAction(operationContext => AnalyzeCreation(operationContext, services), OperationKind.ObjectCreation);
        context.RegisterSymbolAction(symbolContext => AnalyzeConstructors(symbolContext, services), SymbolKind.NamedType);
    }

    private static void AnalyzeCreation(OperationAnalysisContext context, ServiceType services)
    {
        if (context.Operation.Type is INamedTypeSymbol made
            && services.IsServiceClass(made)
            && IsOutsideRegister(made, context.ContainingSymbol))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                Rule,
                context.Operation.Syntax.GetLocation(),
                $"'{made.Name}' is a service, made only in its assembly's Register method; call ServiceLookup.Get for it here"));
        }
    }

    private static void AnalyzeConstructors(SymbolAnalysisContext context, ServiceType services)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (!services.IsServiceClass(type) || type.IsAbstract || type.TypeKind == TypeKind.Struct)
        {
            return;
        }

        foreach (IMethodSymbol constructor in type.InstanceConstructors.Where(IsTooOpen))
        {
            Location location = constructor.IsImplicitlyDeclared ? type.Locations[0] : constructor.Locations[0];
            context.ReportDiagnostic(Diagnostic.Create(
                Rule,
                location,
                $"'{type.Name}' is a service, so its constructor is internal or private, never public or protected"));
        }
    }

    private static bool IsTooOpen(IMethodSymbol constructor) =>
        constructor.DeclaredAccessibility is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal;
}
