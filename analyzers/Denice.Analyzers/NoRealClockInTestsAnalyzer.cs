// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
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
/// A TIMED WAIT is the real clock too: a wait or block with a time limit (<see cref="TimeoutMembers.IsWallTimeWait"/> —
/// <c>ManualResetEventSlim.Wait(TimeSpan.FromSeconds(10))</c>, <c>Thread.Join(5000)</c>,
/// <c>new CancellationTokenSource(TimeSpan)</c>, ...) runs that limit out in wall time, so a starved host fails the test
/// falsely. Outside the same named fixtures it is reported unless its limit provably never elapses
/// (<c>Timeout.Infinite</c>, <c>Timeout.InfiniteTimeSpan</c>) or never waits (a zero poll, <c>0</c> or
/// <c>TimeSpan.Zero</c>): the test waits without a limit and releases the waiter in a <c>finally</c>, or drives the
/// wait with its fake clock. Product (non-test) assemblies are not affected.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NoRealClockInTestsAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0042";

    private const string Category = "Denice.Architecture";

    private const string ClockReason = "is not provably a fake clock; build the container with SystemServicesBuilder...With(new FakeTimeProvider()), hold the FakeTimeProvider and advance it";

    private const string TimedWaitReason = "is a timed wait, which runs out in wall time so a slow host fails the test falsely; wait without a limit and release the waiter in a finally, or drive the wait with the fake clock";

    private const int InfiniteMilliseconds = -1;

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Test code must not get the real clock",
        messageFormat: "'{0}' {1} — the real clock is allowed only in the named real-time fixtures",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "In a test assembly, reading ISystemServices.Clock is a build error unless the container provably carries a fake clock: traced through locals to a SystemServicesBuilder chain that calls With(TimeProvider) or starts from Fake(). A Real() chain without With(TimeProvider) carries the real clock, and an untraceable origin (parameter, field, other call) is reported, so the real clock cannot be passed on through a helper. Unit tests use FakeTimeProvider and move time forward themselves. A timed wait is the real clock too: a wait or block with a time limit (ManualResetEventSlim.Wait, SemaphoreSlim.Wait/WaitAsync, WaitHandle.WaitOne/WaitAll/WaitAny, Task.Wait/WaitAll/WaitAny, Monitor.Wait, Thread.Join, Barrier.SignalAndWait, CountdownEvent.Wait, BlockingCollection.TryTake/TryAdd, a CancellationTokenSource constructor without a TimeProvider, CancellationTokenSource.CancelAfter) is reported unless the limit is Timeout.Infinite, Timeout.InfiniteTimeSpan, 0 or TimeSpan.Zero; wait without a limit and release the waiter in a finally, or drive the wait with the fake clock. The real clock is allowed only in the named fixtures that genuinely measure real time: tests tagged [Trait(\"Category\", \"GpuHardware\")] and the classes listed in RealTimeFixtures (the fixture child process code and the audio, server, process and wiring integration fixtures).");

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
        context.RegisterOperationAction(InspectInvocation, OperationKind.Invocation);
        context.RegisterOperationAction(InspectCreation, OperationKind.ObjectCreation);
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
            Rule, reference.Syntax.GetLocation(), reference.Syntax.ToString(), ClockReason));
    }

    private static void InspectInvocation(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        InspectWait(context, invocation.TargetMethod, invocation.Arguments);
    }

    private static void InspectCreation(OperationAnalysisContext context)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        if (creation.Constructor is { } constructor)
        {
            InspectWait(context, constructor, creation.Arguments);
        }
    }

    private static void InspectWait(OperationAnalysisContext context, IMethodSymbol method, ImmutableArray<IArgumentOperation> arguments)
    {
        IArgumentOperation? limit = arguments.FirstOrDefault(argument => argument.Parameter is { } parameter && TimeoutMembers.IsTimeoutParameter(parameter));
        if (limit is null
            || !TimeoutMembers.IsWallTimeWait(method, method.ContainingType)
            || TakesNoWallTime(limit.Value)
            || RealTimeFixtures.Allows(context.ContainingSymbol))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            Rule, context.Operation.Syntax.GetLocation(), context.Operation.Syntax.ToString(), TimedWaitReason));
    }

    // A limit that provably never elapses (infinite) or never waits (zero) takes no wall time; any other value — a
    // literal, a computed span, a parameter — is a wall-time limit.
    private static bool TakesNoWallTime(IOperation limit)
    {
        if (limit.ConstantValue is { HasValue: true, Value: int milliseconds })
        {
            return milliseconds is InfiniteMilliseconds or 0;
        }

        return limit is IFieldReferenceOperation { Field: var field }
            && ((WellKnownType.Is(field.ContainingType, KnownNamespaces.SystemThreading, "Timeout") && string.Equals(field.Name, "InfiniteTimeSpan", StringComparison.Ordinal))
                || (WellKnownType.Is(field.ContainingType, KnownNamespaces.System, "TimeSpan") && string.Equals(field.Name, "Zero", StringComparison.Ordinal)));
    }

    private static bool IsContainerClock(IPropertySymbol property)
    {
        return BoundaryServices.IsClockAccessor(property)
            && WellKnownType.Is(property.ContainingType, KnownNamespaces.DeniceAbstractionsContracts, BoundaryServices.ContainerName);
    }
}
