// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// In test code, getting the real clock is a build error (DN0042). A unit test uses a <c>FakeTimeProvider</c> and
/// moves time forward itself, so its timing assertions are exact on any host instead of depending on machine load. In
/// a test assembly (name ending in <c>.Tests</c>) every read of <c>ISystemServices.Clock</c> is reported unless the
/// container is PROVABLY fake-clocked (<see cref="FakeClockOrigin"/>): traced through locals to a
/// <c>SystemServicesBuilder</c> chain that substitutes the clock with <c>With(TimeProvider)</c> or starts from
/// <c>Fake()</c>. A <c>Real()</c> chain without <c>With(TimeProvider)</c> is the real clock, and an origin that cannot be
/// traced (a parameter, a field, another method's result) is reported too, so the real clock cannot be passed on
/// through a helper. Reading the clock is the only way test code gets the real one: a direct
/// <c>TimeProvider.System</c> and every raw wall-clock read are already banned by DN0015. The real clock is allowed only
/// in the NAMED hardware and integration fixtures that genuinely measure real time (<see cref="RealTimeFixtures"/>):
/// GpuHardware-tagged tests, the code that runs inside the fixture child process, and the listed integration fixtures.
/// Product (non-test) assemblies are not affected.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NoRealClockInTestsAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0042";

    private const string Category = "Denice.Architecture";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Test code must not get the real clock",
        messageFormat: "'{0}' is not provably a fake clock; build the container with SystemServicesBuilder...With(new FakeTimeProvider()), hold the FakeTimeProvider and advance it — the real clock is allowed only in the named real-time fixtures",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "In a test assembly, reading ISystemServices.Clock is a build error unless the container provably carries a fake clock: traced through locals to a SystemServicesBuilder chain that calls With(TimeProvider) or starts from Fake(). A Real() chain without With(TimeProvider) carries the real clock, and an untraceable origin (parameter, field, other call) is reported, so the real clock cannot be passed on through a helper. Unit tests use FakeTimeProvider and move time forward themselves. The real clock is allowed only in the named fixtures that genuinely measure real time: tests tagged [Trait(\"Category\", \"GpuHardware\")] and the classes listed in RealTimeFixtures (the fixture child process code and the audio, server, process and wiring integration fixtures).");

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
        // Test assemblies only: product code reads the injected clock, which is exactly what it should do.
        if (!TestAssembly.IsTestAssembly(context.Compilation))
        {
            return;
        }

        context.RegisterOperationAction(Inspect, OperationKind.PropertyReference);
    }

    private static void Inspect(OperationAnalysisContext context)
    {
        var reference = (IPropertyReferenceOperation)context.Operation;
        if (!IsContainerClock(reference.Property)
            || FakeClockOrigin.IsProvablyFake(reference.Instance)
            || RealTimeFixtures.Allows(context.ContainingSymbol))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            Rule, reference.Syntax.GetLocation(), reference.Syntax.ToString()));
    }

    private static bool IsContainerClock(IPropertySymbol property)
    {
        return BoundaryServices.IsClockAccessor(property)
            && WellKnownType.Is(property.ContainingType, KnownNamespaces.DeniceAbstractionsContracts, BoundaryServices.ContainerName);
    }
}
