// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// The single source of truth for the bounded-timeout members the two timeout rules share — <c>Task.Delay</c>,
/// <c>Task.WaitAsync</c>, a <c>CancellationTokenSource</c> constructor, and <c>CancellationTokenSource.CancelAfter</c> —
/// so their type-and-name identities are spelled once (LESSON 1, DRY) rather than duplicated across the analyzers, the
/// same way <see cref="TimeMembers"/> owns the DN0012/DN0015 environment-clock split. The timeout-must-use-TimeProvider rule (DN0038) recognizes its timeout members through these
/// predicates and applies its own policy on top: it bans only the overload that omits a <c>TimeProvider</c>. The
/// recognition of "this member is a bounded timeout" lives here once; DN0038's <c>Thread.Sleep</c> blocking sleep stays
/// in its own analyzer, since it is not a bounded-timeout member. It also owns the timed-WAIT members the no-real-clock
/// rule (DN0042) reports in unit tests: a blocking or async wait that takes a timeout runs that timeout out in wall time.
/// </summary>
internal static class TimeoutMembers
{
    private const string TimeProviderName = "TimeProvider";
    private const string MillisecondsPrefix = "milliseconds";

    // Each wait/block member whose timeout overloads wait in wall time: its namespace, its declaring type, its name.
    private static readonly ImmutableArray<(string Namespace, string Type, string Member)> TimedWaits = ImmutableArray.Create(
        (KnownNamespaces.SystemThreading, "ManualResetEventSlim", "Wait"),
        (KnownNamespaces.SystemThreading, "SemaphoreSlim", "Wait"),
        (KnownNamespaces.SystemThreading, "SemaphoreSlim", "WaitAsync"),
        (KnownNamespaces.SystemThreading, "WaitHandle", "WaitOne"),
        (KnownNamespaces.SystemThreading, "WaitHandle", "WaitAll"),
        (KnownNamespaces.SystemThreading, "WaitHandle", "WaitAny"),
        (KnownNamespaces.SystemThreading, "Monitor", "Wait"),
        (KnownNamespaces.SystemThreading, "Thread", "Join"),
        (KnownNamespaces.SystemThreading, "Barrier", "SignalAndWait"),
        (KnownNamespaces.SystemThreading, "CountdownEvent", "Wait"),
        (KnownNamespaces.SystemThreading, "CancellationTokenSource", "CancelAfter"),
        (KnownNamespaces.SystemThreadingTasks, "Task", "Wait"),
        (KnownNamespaces.SystemThreadingTasks, "Task", "WaitAll"),
        (KnownNamespaces.SystemThreadingTasks, "Task", "WaitAny"),
        (KnownNamespaces.SystemCollectionsConcurrent, "BlockingCollection", "TryTake"),
        (KnownNamespaces.SystemCollectionsConcurrent, "BlockingCollection", "TryAdd"));

    /// <summary>
    /// Gets a value indicating whether the member use is <c>Task.Delay</c> — a delay wait. Recognized by DN0038 (which
    /// requires its <c>TimeProvider</c> overload).
    /// </summary>
    /// <param name="member">The referenced member.</param>
    /// <param name="type">The type that declares it.</param>
    /// <returns><see langword="true"/> when the member is <c>System.Threading.Tasks.Task.Delay</c>.</returns>
    internal static bool IsTaskDelay(ISymbol member, INamedTypeSymbol type) =>
        WellKnownType.Is(type, KnownNamespaces.SystemThreadingTasks, "Task")
        && string.Equals(member.Name, "Delay", StringComparison.Ordinal);

    /// <summary>
    /// Gets a value indicating whether the member use is <c>Task.WaitAsync</c> — a bounded await. Recognized by DN0038
    /// (which requires its <c>TimeProvider</c> overload).
    /// </summary>
    /// <param name="member">The referenced member.</param>
    /// <param name="type">The type that declares it.</param>
    /// <returns><see langword="true"/> when the member is <c>System.Threading.Tasks.Task.WaitAsync</c>.</returns>
    internal static bool IsTaskWaitAsync(ISymbol member, INamedTypeSymbol type) =>
        WellKnownType.Is(type, KnownNamespaces.SystemThreadingTasks, "Task")
        && string.Equals(member.Name, "WaitAsync", StringComparison.Ordinal);

    /// <summary>
    /// Gets a value indicating whether the member use is a <c>CancellationTokenSource</c> constructor (any overload).
    /// DN0038 layers on its own "carries a timeout AND omits a <c>TimeProvider</c>" policy.
    /// </summary>
    /// <param name="member">The referenced member.</param>
    /// <param name="type">The type that declares it.</param>
    /// <returns><see langword="true"/> when the member is a <c>System.Threading.CancellationTokenSource</c> constructor.</returns>
    internal static bool IsCancellationTokenSourceConstructor(ISymbol member, INamedTypeSymbol type) =>
        WellKnownType.Is(type, KnownNamespaces.SystemThreading, "CancellationTokenSource")
        && member is IMethodSymbol { MethodKind: MethodKind.Constructor };

    /// <summary>
    /// Gets a value indicating whether <paramref name="method"/> is a wait whose timeout, when it takes one, runs out in
    /// wall time (DN0042): <c>ManualResetEventSlim.Wait</c>, <c>SemaphoreSlim.Wait</c>/<c>WaitAsync</c>,
    /// <c>WaitHandle.WaitOne</c>/<c>WaitAll</c>/<c>WaitAny</c>, <c>Monitor.Wait</c>, <c>Thread.Join</c>,
    /// <c>Barrier.SignalAndWait</c>, <c>CountdownEvent.Wait</c>, <c>Task.Wait</c>/<c>WaitAll</c>/<c>WaitAny</c>,
    /// <c>BlockingCollection.TryTake</c>/<c>TryAdd</c>, <c>CancellationTokenSource.CancelAfter</c>, and a
    /// <c>CancellationTokenSource</c> constructor without a <c>TimeProvider</c> (one with a <c>TimeProvider</c> runs on
    /// that clock). Whether the call takes a timeout is <see cref="IsTimeoutParameter"/>'s question.
    /// </summary>
    /// <param name="method">The called method or constructor.</param>
    /// <param name="type">The type that declares it.</param>
    /// <returns><see langword="true"/> when the member is one of the wall-time waits.</returns>
    internal static bool IsWallTimeWait(IMethodSymbol method, INamedTypeSymbol type) =>
        TimedWaits.Any(wait => WellKnownType.Is(type, wait.Namespace, wait.Type) && string.Equals(method.Name, wait.Member, StringComparison.Ordinal))
        || (IsCancellationTokenSourceConstructor(method, type) && !HasTimeProviderParameter(method));

    /// <summary>
    /// Gets a value indicating whether <paramref name="parameter"/> is a wait's timeout or delay: a
    /// <c>TimeSpan</c>, or an <c>int</c> count of milliseconds (<c>millisecondsTimeout</c>, <c>millisecondsDelay</c>).
    /// </summary>
    /// <param name="parameter">A parameter of a wait member.</param>
    /// <returns><see langword="true"/> when the parameter carries the wait's time limit.</returns>
    internal static bool IsTimeoutParameter(IParameterSymbol parameter) =>
        WellKnownType.Is(parameter.Type as INamedTypeSymbol, KnownNamespaces.System, "TimeSpan")
        || (parameter.Type.SpecialType == SpecialType.System_Int32 && parameter.Name.StartsWith(MillisecondsPrefix, StringComparison.Ordinal));

    /// <summary>
    /// Gets a value indicating whether <paramref name="method"/> takes a <c>System.TimeProvider</c> — the overload whose
    /// timeout runs on that clock rather than the system's.
    /// </summary>
    /// <param name="method">The method or constructor.</param>
    /// <returns><see langword="true"/> when one of its parameters is a <c>TimeProvider</c>.</returns>
    internal static bool HasTimeProviderParameter(IMethodSymbol method) =>
        method.Parameters.Any(parameter => WellKnownType.Is(parameter.Type as INamedTypeSymbol, KnownNamespaces.System, TimeProviderName));
}
