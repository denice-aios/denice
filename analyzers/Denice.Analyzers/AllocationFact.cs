// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// One thing a method body does that DN0118 judges: an allocation (with what allocates), or a call (with its target and
/// whether the call is dispatched at run time, so its target is not known from the call).
/// </summary>
internal sealed class AllocationFact
{
    private AllocationFact(string? allocation, IMethodSymbol? target, bool dispatched, Location location)
    {
        Allocation = allocation;
        Target = target;
        Dispatched = dispatched;
        Location = location;
    }

    /// <summary>Gets what allocates, or null for a call.</summary>
    internal string? Allocation { get; }

    /// <summary>Gets the called method, or null for an allocation.</summary>
    internal IMethodSymbol? Target { get; }

    /// <summary>Gets a value indicating whether the call is dispatched at run time (virtual, abstract or an interface member).</summary>
    internal bool Dispatched { get; }

    /// <summary>Gets where it is.</summary>
    internal Location Location { get; }

    /// <summary>An allocation.</summary>
    /// <param name="what">What allocates, as the message says it ("creates a List&lt;int&gt;").</param>
    /// <param name="location">Where.</param>
    /// <returns>The fact.</returns>
    internal static AllocationFact Allocates(string what, Location location) => new(what, null, false, location);

    /// <summary>A call.</summary>
    /// <param name="target">The called method.</param>
    /// <param name="dispatched">Whether the call is dispatched at run time.</param>
    /// <param name="location">Where.</param>
    /// <returns>The fact.</returns>
    internal static AllocationFact Calls(IMethodSymbol target, bool dispatched, Location location) => new(null, target, dispatched, location);
}
