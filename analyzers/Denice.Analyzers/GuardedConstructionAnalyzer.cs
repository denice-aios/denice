// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// Reports a guarded construction made outside its one designated site. Two guarded constructions, each with its own
/// diagnostic id and site:
/// <list type="bullet">
/// <item><b>DN0017</b> — a use of <c>ServiceLookup.Start</c> or <c>ServiceLookup.Run</c> (a call or a captured method
/// group), which start production, legal only inside <c>Program</c> in <c>Denice.Runtime</c>. The lookup's <c>ServiceLookup</c> is matched by
/// namespace, name AND its own assembly (<see cref="LookupMembers"/>), so a same-named decoy is never the lookup, and the
/// composition point by namespace, name AND assembly too (<see cref="CompositionPoint.EnclosesProgram"/>), so a decoy
/// <c>Program</c> is reported. Production starts once, at the top; everything else gets services with
/// <c>ServiceLookup.Get</c>, and a test changes what it gets through a test layer, never by starting the lookup;</item>
/// <item><b>DN0027</b> — an <see cref="IObjectCreationOperation"/> of the shared copy-on-write store
/// <c>InMemoryFileSystemStore</c> (matched by namespace + name in <c>Denice.TestHelpers</c>), gated to the
/// <c>Denice.TestHelpers</c> compilation and legal only inside <c>FileSystemOverlay</c>
/// (store-single-construction-rule). The store is <c>internal</c> to TestHelpers with no <c>InternalsVisibleTo</c> to
/// the <c>.Tests</c> projects, so accessibility already blocks a test from constructing it; this rule closes the
/// residual within-TestHelpers path, so every file service a test layer fakes is guaranteed the SAME store by
/// construction — a <c>new InMemoryFileSystemStore(...)</c> anywhere in TestHelpers other than the overlay is a build
/// error.</item>
/// </list>
/// Both are the same shape: a construction that must happen at exactly one site, a build error elsewhere rather than a
/// matter of discipline. The designated sites live in <see cref="CompositionPoint"/>.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class GuardedConstructionAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier for starting the service lookup outside <c>Program</c>.
    /// </summary>
    public const string StartDiagnosticId = "DN0017";

    /// <summary>
    /// The diagnostic identifier for an <c>InMemoryFileSystemStore</c> construction outside <c>FileSystemOverlay</c>.
    /// </summary>
    public const string StoreDiagnosticId = "DN0027";

    private const string Category = "Denice.Architecture";

    private static readonly DiagnosticDescriptor StartRule = new(
        id: StartDiagnosticId,
        title: LookupMembers.StartDescription + " must be called only in " + CompositionPoint.ProgramDescription,
        messageFormat: "'{0}' is used outside " + CompositionPoint.ProgramDescription + "; production starts the lookup once, there — get services with ServiceLookup.Get, and change them in a test through a test layer",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "ServiceLookup.Start and ServiceLookup.Run (Denice.Composition) start production and may be called only inside Program in the Denice.Runtime assembly, the one composition point. Everywhere else gets a service with ServiceLookup.Get where it is used, and a test changes what it gets by putting a test layer on the lookup (TestLookup.Begin), never by starting it. A call or a captured method group anywhere else is a build error.");

    private static readonly DiagnosticDescriptor StoreRule = new(
        id: StoreDiagnosticId,
        title: "The InMemoryFileSystemStore must be constructed only inside FileSystemOverlay",
        messageFormat: "Store construction '{0}' is outside FileSystemOverlay; every faked file service must share the one store the overlay constructs, so get it through the test layer's SimulateFileSystem or FakeFileSystem instead of constructing a second store",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "The shared copy-on-write store InMemoryFileSystemStore may be constructed only inside FileSystemOverlay, within the Denice.TestHelpers compilation. The file services a test layer fakes all take the SAME store, so a second construction anywhere else in TestHelpers would split them across two stores; constructing one outside the overlay is a build error. The store is internal with no InternalsVisibleTo to the .Tests projects, so accessibility already blocks tests from constructing it — this rule closes the residual within-TestHelpers path.");

    private static readonly ImmutableArray<DiagnosticDescriptor> SupportedRules =
        ImmutableArray.Create(StartRule, StoreRule);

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
        context.RegisterCompilationStartAction(context => MemberUseScanner.Register(context, Inspect));
    }

    private static void Inspect(OperationAnalysisContext context, ISymbol member, INamedTypeSymbol type)
    {
        // DN0017: starting the lookup is legal only in Program, the composition point.
        if (LookupMembers.IsStart(member))
        {
            if (!CompositionPoint.EnclosesProgram(context.ContainingSymbol))
            {
                Report(context, StartRule, member, type);
            }

            return;
        }

        // DN0027: constructing the shared InMemoryFileSystemStore is legal only inside FileSystemOverlay, and only in
        // the Denice.TestHelpers compilation (store-single-construction-rule).
        if (TestHelperTypes.IsStoreConstruction(context.Operation, type)
            && string.Equals(context.Compilation.AssemblyName, TestAssembly.TestHelpersName, StringComparison.Ordinal)
            && !CompositionPoint.EnclosesOverlay(context.ContainingSymbol))
        {
            Report(context, StoreRule, member, type);
        }
    }

    private static void Report(OperationAnalysisContext context, DiagnosticDescriptor rule, ISymbol member, INamedTypeSymbol type)
    {
        context.ReportDiagnostic(Diagnostic.Create(
            rule, context.Operation.Syntax.GetLocation(), MemberUseScanner.Describe(member, type)));
    }
}
