// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// Reports a reference to a type from the <c>Denice.TestHelpers</c> assembly — <c>TestLookup</c> and its test layer,
/// the in-memory fakes, the proxies — made from an assembly that is not a test assembly. The test helpers put fakes on
/// the service lookup without calling <c>ServiceLookup.Start</c>, so DN0017 does not cover them; this rule is the wall.
/// It keeps the shipped executable from ever being built against fake state: only a test project (an assembly whose
/// name ends in <c>.Tests</c>) may reach the test helpers. Built on the same assembly-name gate as DN0008 and
/// DN0011.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class TestHelpersOnlyInTestsAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0018";

    private const string Category = "Denice.Architecture";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Denice.TestHelpers may be referenced only from test assemblies",
        messageFormat: "Type '{0}' from Denice.TestHelpers is referenced from a non-test assembly; only a test project (name ending in .Tests) may use the test helpers, so the shipped executable is never built against fake state",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A type from the Denice.TestHelpers assembly (TestLookup and its test layer, the fakes, the proxies) may be referenced only from a test assembly whose name ends in .Tests. Shipping code never references TestHelpers, so the shipped executable cannot be run against the fakes the helpers put on the service lookup.");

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
        // Test assemblies are the one place the helpers are allowed; the helpers assembly itself references its own
        // types freely. Everything else is shipping code and must not touch the helpers. The "TestHelpers OR .Tests"
        // disjunction is the shared TestAssembly.IsTestSystemAssembly predicate, owned once so it cannot drift.
        if (TestAssembly.IsTestSystemAssembly(context.Compilation))
        {
            return;
        }

        MemberUseScanner.Register(context, Inspect);
    }

    private static void Inspect(OperationAnalysisContext context, ISymbol member, INamedTypeSymbol type)
    {
        if (TestAssembly.IsFromTestHelpers(type))
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, context.Operation.Syntax.GetLocation(), type.Name));
        }
    }
}
