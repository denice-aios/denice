// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// Reports a reach from a per-OS implementation library (<c>.MacOS</c>/<c>.Linux</c>/<c>.Windows</c>) into the shared
/// desktop run (<c>Denice.Desktop.DesktopRun</c>, in <c>Denice.Desktop</c>) that is not <c>DesktopRun.Create</c> called from
/// that library's <c>PlatformServices</c>. PlatformServices builds the OS's owners, then its desktop host, then the one
/// run over it (core-layering design §1), so the run is created in exactly one place per OS and nothing else in the
/// library drives it. The shared body is <see cref="OneDoorRule"/>; this rule supplies only its calling libraries, its
/// guarded type, its door and its site.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DesktopRunOneDoorAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0043";

    private const string Category = "Denice.Architecture";

    private const string DesktopAssemblyName = "Denice.Desktop";

    private const string RunTypeName = "DesktopRun";

    private const string DoorMethodName = "Create";

    private const string SiteFailure = "the call site is not the per-OS " + CrossPlatformBoundary.RootName + ".PlatformServices";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "The shared desktop run is created only by DesktopRun.Create(), and only in PlatformServices",
        messageFormat: "Reach from '{0}' into the shared desktop run is permitted only through the one door DesktopRun.Create(), called from the per-OS PlatformServices: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A per-OS implementation library (.MacOS/.Linux/.Windows) reaches Denice.Desktop's run only as DesktopRun.Create(host), called from its PlatformServices, which builds the OS's owners, then its desktop host, then the run. Any other member of DesktopRun, or the door called from any other type, is reported.");

    private static readonly ImmutableArray<DiagnosticDescriptor> SupportedRules = ImmutableArray.Create(Rule);

    // Cached so no delegate is allocated per analyzed operation.
    private static readonly Func<string?, bool> IsCallingLibrary = CrossPlatformBoundary.IsPerOsImplementationAssembly;

    private static readonly Func<INamedTypeSymbol, bool> IsRunType =
        type => WellKnownType.IsInAssembly(type.OriginalDefinition, DesktopAssemblyName, RunTypeName, DesktopAssemblyName);

    private static readonly Func<ISymbol, INamedTypeSymbol, bool> IsDoorMember =
        (member, type) => member is IMethodSymbol { IsStatic: true } method
            && string.Equals(method.Name, DoorMethodName, StringComparison.Ordinal)
            && IsRunType(type);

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
        OneDoorRule.RegisterCallGate(context, Rule, IsCallingLibrary, IsRunType, IsDoorMember, IsPlatformServicesSite, SiteFailure);
    }

    // The site of a call to the door: a member of the per-OS PlatformServices, a lambda in one included.
    private static bool IsPlatformServicesSite(ISymbol? site) => PlatformFactory.IsFactoryType(site?.ContainingType);
}
