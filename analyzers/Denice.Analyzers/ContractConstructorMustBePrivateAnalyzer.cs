// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// Reports a class that implements a contract interface but whose constructor is open to code outside its one door.
/// Loosened while the code moves to the lookup (Tim, 2026-12-02 ~9 PM, "keep-old-loosened"): a constructor may be
/// <c>internal</c> instead of <c>private</c> only if every construction of the class in its assembly is inside that
/// assembly's <c>Register</c> method. Any other construction fails the build. When DN0045 (made only in Register) reaches
/// zero, it takes over and this rule retires.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ContractConstructorMustBePrivateAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0003";

    private const string Category = "Denice.Architecture";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Contract implementation constructor must be private, or internal and called only in Register",
        messageFormat: "'{0}' implements a contract interface, so its constructor must be private, or internal with every construction inside its assembly's Register method",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A class that implements a contract interface must have a private constructor, or an internal one whose every construction in its assembly is inside that assembly's Register method.",
        customTags: WellKnownDiagnosticTags.CompilationEnd);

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

    private static void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        var madeOutsideRegister = new ConcurrentDictionary<INamedTypeSymbol, bool>(SymbolEqualityComparer.Default);
        var contracts = new ConcurrentBag<INamedTypeSymbol>();
        context.RegisterOperationAction(
            operationContext =>
            {
                if (operationContext.Operation.Type is INamedTypeSymbol made
                    && ContractPattern.IsContractImplementation(made)
                    && ConstructionOnlyInRegisterAnalyzer.IsOutsideRegister(made, operationContext.ContainingSymbol))
                {
                    madeOutsideRegister[made.OriginalDefinition] = true;
                }
            },
            OperationKind.ObjectCreation);
        context.RegisterSymbolAction(
            symbolContext =>
            {
                var type = (INamedTypeSymbol)symbolContext.Symbol;
                if (ContractPattern.IsContractImplementation(type))
                {
                    contracts.Add(type);
                }
            },
            SymbolKind.NamedType);
        context.RegisterCompilationEndAction(endContext =>
        {
            foreach (INamedTypeSymbol type in contracts)
            {
                Report(endContext, type, madeOutsideRegister.ContainsKey(type.OriginalDefinition));
            }
        });
    }

    private static void Report(CompilationAnalysisContext context, INamedTypeSymbol type, bool madeOutsideRegister)
    {
        var declaredConstructors = type.InstanceConstructors
            .Where(constructor => !constructor.IsImplicitlyDeclared)
            .ToImmutableArray();

        if (declaredConstructors.Length == 0)
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, type.Locations[0], type.Name));
            return;
        }

        foreach (IMethodSymbol constructor in declaredConstructors)
        {
            bool loosened = constructor.DeclaredAccessibility == Accessibility.Internal && !madeOutsideRegister;
            if (constructor.DeclaredAccessibility != Accessibility.Private && !loosened)
            {
                context.ReportDiagnostic(Diagnostic.Create(Rule, constructor.Locations[0], type.Name));
            }
        }
    }
}
