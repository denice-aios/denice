// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// Reports an object that keeps a service (Tim, 2026-12-02: "I would argue you should never store a service. Only ever
/// call Get and then use it. The locator should be able to give it to you super fast. That way we can swap a change at any
/// time and the code is forced to get the update."). An instance field, an auto-property's hidden field, or the hidden
/// field of a captured primary-constructor parameter, whose type's tree holds a service type (<see cref="ServiceType"/>) is reported: the code
/// calls <c>ServiceLookup.Get</c> where it uses the service and holds it only in a local. Statics are DN0024's. The test
/// assemblies keep their fakes as they like and the lookup's own assembly holds the services, so neither is analysed.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NoStoredServiceAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0044";

    private const string Category = "Denice.Architecture";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Never store a service: call ServiceLookup.Get where it is used",
        messageFormat: "'{0}' keeps a service ({1}); call ServiceLookup.Get<T>() where the service is used and hold it only in a local",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "An instance field, auto-property or captured primary-constructor parameter must not hold a service (a type located through Registrar.Shared or Registrar.Each in any project of the solution: the registered type, or the class its factory makes with new), anywhere in its type. A service is fetched with ServiceLookup.Get at the point of use and held only in a local variable, so a swapped registration reaches the code on its next call.");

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
        if (TestAssembly.IsTestSystemAssembly(context.Compilation)
            || string.Equals(context.Compilation.AssemblyName, ServiceType.LookupAssemblyName, StringComparison.Ordinal))
        {
            return;
        }

        ServiceType services = ServiceType.Of(context.Compilation, context.Options, context.CancellationToken);
        context.RegisterSymbolAction(symbolContext => AnalyzeType(symbolContext, services), SymbolKind.NamedType);
    }

    private static void AnalyzeType(SymbolAnalysisContext context, ServiceType services)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct))
        {
            return;
        }

        foreach (IFieldSymbol field in ServiceType.StoringInstanceFields(type))
        {
            if (!services.InTree(field.Type))
            {
                continue;
            }

            ISymbol shown = field.AssociatedSymbol ?? field;
            if (shown.Locations.FirstOrDefault(location => location.IsInSource) is { } location)
            {
                context.ReportDiagnostic(Diagnostic.Create(Rule, location, NameOf(shown), TypeTree.Describe(field.Type)));
            }
        }
    }

    // A captured primary-constructor parameter's hidden field is named "<name>P"; it is shown as the parameter.
    private static string NameOf(ISymbol shown) =>
        shown.IsImplicitlyDeclared && shown.Name.StartsWith("<", StringComparison.Ordinal) && shown.Name.IndexOf('>') is > 1 and int end
            ? shown.Name.Substring(1, end - 1)
            : shown.Name;
}
