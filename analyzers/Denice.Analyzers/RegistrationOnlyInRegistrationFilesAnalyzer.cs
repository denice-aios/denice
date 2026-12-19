// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// Reports a registration — a <c>Registrar.Shared&lt;T&gt;</c>, <c>Registrar.Each&lt;T&gt;</c> or
/// <c>Registrar.Add&lt;T&gt;</c> call, as <see cref="LocatedRegistrations"/> reads it — in a production assembly's file
/// that is not named <c>Registration.cs</c> or <c>PlatformServices.cs</c>. The build's located-types pass reads only those
/// files, so a registration anywhere else would never make its type a service. The category comes from the build's binary
/// categories file (<see cref="BinaryCategories"/>): test and analyzer assemblies, a compilation given no categories file,
/// and the lookup's own assembly (Denice.Composition) are never reported.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RegistrationOnlyInRegistrationFilesAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0107";

    private const string Category = "Denice.Architecture";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "A production registration is written only in Registration.cs or PlatformServices.cs",
        messageFormat: "The registration of '{0}' is in '{1}'; a production assembly registers only in a file named Registration.cs or PlatformServices.cs",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "In a production assembly, every Registrar.Shared, Registrar.Each and Registrar.Add call is written in a file named Registration.cs or PlatformServices.cs. The build reads what is located (what the service rules treat as a service) only from those files, so a registration anywhere else would go unseen. Test and analyzer assemblies, and Denice.Composition itself, are not checked.");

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
        context.RegisterCompilationStartAction(startContext =>
        {
            if (string.Equals(startContext.Compilation.AssemblyName, ServiceType.LookupAssemblyName, StringComparison.Ordinal)
                || BinaryCategories.Read(startContext.Options, startContext.CancellationToken).CategoryOf(startContext.Compilation) != BinaryCategory.Production)
            {
                return;
            }

            startContext.RegisterSyntaxNodeAction(Analyze, SyntaxKind.InvocationExpression);
        });
    }

    private static void Analyze(SyntaxNodeAnalysisContext context)
    {
        if (!LocatedRegistrations.IsCandidate(context.Node)
            || LocatedRegistrations.IsRegistrationFile(context.Node.SyntaxTree.FilePath)
            || LocatedRegistrations.Read((InvocationExpressionSyntax)context.Node, context.SemanticModel, context.CancellationToken) is not { } registration)
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            Rule,
            registration.Site,
            registration.Located.ToDisplayString(),
            LocatedRegistrations.FileNameOf(context.Node.SyntaxTree.FilePath)));
    }
}
