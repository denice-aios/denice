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
/// a test assembly (name ending in <c>.Tests</c>) getting the clock from the service lookup is reported:
/// <c>ServiceLookup.Get&lt;T&gt;()</c> or a factory's <c>Resolver.Get&lt;T&gt;()</c> (<see cref="LookupMembers"/>), called
/// or captured, where <c>T</c> is <c>TimeProvider</c> or any type derived from it (<see cref="TimeMembers.IsClock"/>). A
/// test puts its <c>FakeTimeProvider</c> on its test layer and reads time from the instance it holds, never from the
/// lookup, so it can never read the real clock by falling through to production. Getting it from the lookup is the only
/// way test code gets the real one: a direct <c>TimeProvider.System</c> and every raw wall-clock read are already banned
/// by DN0015. The real clock is allowed only
/// in the NAMED hardware and integration fixtures that genuinely measure real time (<see cref="RealTimeFixtures"/>):
/// GpuHardware-tagged tests, the code that runs inside the fixture child process, and the listed integration fixtures.
/// A TIMED WAIT is the real clock too: a wait or block with a time limit (<see cref="TimeoutMembers.IsWallTimeWait"/> —
/// <c>ManualResetEventSlim.Wait(TimeSpan.FromSeconds(10))</c>, <c>Thread.Join(5000)</c>,
/// <c>new CancellationTokenSource(TimeSpan)</c>, ...) runs that limit out in wall time, so a starved host fails the test
/// falsely. Outside the same named fixtures it is reported unless its limit provably never elapses
/// (<c>Timeout.Infinite</c>, <c>Timeout.InfiniteTimeSpan</c>) or never waits (a zero poll, <c>0</c> or
/// <c>TimeSpan.Zero</c>): the test waits without a limit and releases the waiter in a <c>finally</c>, or drives the
/// wait with its fake clock. Product (non-test) assemblies are not affected, and neither is product source a test project
/// links in (a type outside the test assembly's root namespace).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NoRealClockInTestsAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0042";

    private const string Category = "Denice.Architecture";

    private const string ClockReason = "gets the clock from the service lookup, which falls through to the real clock; put a FakeTimeProvider on the test layer with Use<TimeProvider>, hold it and advance it";

    private const string TimedWaitReason = "is a timed wait, which runs out in wall time so a slow host fails the test falsely; wait without a limit and release the waiter in a finally, or drive the wait with the fake clock";

    private const int InfiniteMilliseconds = -1;

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Test code must not get the real clock",
        messageFormat: "'{0}' {1} — the real clock is allowed only in the named real-time fixtures",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "In a test assembly, getting the clock from the service lookup — ServiceLookup.Get<T>() or Resolver.Get<T>(), called or captured, where T is TimeProvider or a type derived from it — is a build error. A test puts a FakeTimeProvider on its test layer (Use<TimeProvider>), holds it and moves time forward itself, so it can never read the real clock by falling through to production. A timed wait is the real clock too: a wait or block with a time limit (ManualResetEventSlim.Wait, SemaphoreSlim.Wait/WaitAsync, WaitHandle.WaitOne/WaitAll/WaitAny, Task.Wait/WaitAll/WaitAny, Monitor.Wait, Thread.Join, Barrier.SignalAndWait, CountdownEvent.Wait, BlockingCollection.TryTake/TryAdd, a CancellationTokenSource constructor without a TimeProvider, CancellationTokenSource.CancelAfter) is reported unless the limit is Timeout.Infinite, Timeout.InfiniteTimeSpan, 0 or TimeSpan.Zero; wait without a limit and release the waiter in a finally, or drive the wait with the fake clock. The real clock is allowed only in the named fixtures that genuinely measure real time: tests tagged [Trait(\"Category\", \"GpuHardware\")] and the classes listed in RealTimeFixtures (the fixture child process code and the audio, server, process and wiring integration fixtures).");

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

        MemberUseScanner.Register(context, InspectClockGet);
        context.RegisterOperationAction(InspectInvocation, OperationKind.Invocation);
        context.RegisterOperationAction(InspectCreation, OperationKind.ObjectCreation);
    }

    private static void InspectClockGet(OperationAnalysisContext context, ISymbol member, INamedTypeSymbol type)
    {
        if (!TimeMembers.IsClock(LookupMembers.RequestedType(member))
            || RealTimeFixtures.Allows(context.ContainingSymbol)
            || IsLinkedProductCode(context))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            Rule, context.Operation.Syntax.GetLocation(), context.Operation.Syntax.ToString(), ClockReason));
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
            || RealTimeFixtures.Allows(context.ContainingSymbol)
            || IsLinkedProductCode(context))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            Rule, context.Operation.Syntax.GetLocation(), context.Operation.Syntax.ToString(), TimedWaitReason));
    }

    // Product source a test project compiles in through a link (the Linux speech bridge is linked into the tests on every
    // leg) is product code, judged where it ships: it reads the clock from the lookup as all product code does. It is
    // told apart by its namespace: outside the test assembly's own root namespace, with no "...Tests" part; code in the
    // global namespace counts as test code.
    private static bool IsLinkedProductCode(OperationAnalysisContext context)
    {
        INamespaceSymbol? space = context.ContainingSymbol.ContainingNamespace;
        if (space is null || space.IsGlobalNamespace)
        {
            return false;
        }

        string name = space.ToDisplayString();
        string root = context.Compilation.AssemblyName ?? string.Empty;
        return !string.Equals(name, root, StringComparison.Ordinal)
            && !name.StartsWith(root + ".", StringComparison.Ordinal)
            && !IsTestNamespace(space);
    }

    // Test code from another test assembly keeps a namespace with a "...Tests" part (Denice.CrossPlatform.Tests), so it
    // is never taken for linked product code.
    private static bool IsTestNamespace(INamespaceSymbol space)
    {
        for (INamespaceSymbol? part = space; part is { IsGlobalNamespace: false }; part = part.ContainingNamespace)
        {
            if (part.Name.EndsWith("Tests", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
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
}
