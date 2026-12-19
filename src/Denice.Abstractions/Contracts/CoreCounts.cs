// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;

namespace Denice.Abstractions.Contracts;

/// <summary>
/// A processor's counts, as one system read gives them: its physical cores, its logical processors (threads), and its
/// physical cores of each kind, the lowest-performance kind first.
/// </summary>
/// <param name="PhysicalCores">The number of physical cores.</param>
/// <param name="LogicalThreads">The number of logical processors.</param>
/// <param name="CoresByClass">The physical cores of each kind, the lowest-performance kind first.</param>
public sealed record CoreCounts(
    MachineFact<int> PhysicalCores,
    MachineFact<int> LogicalThreads,
    MachineFact<ImmutableArray<int>> CoresByClass)
{
    /// <summary>Counts the physical cores the system lists.</summary>
    /// <param name="cores">Every physical core, with its kind and its logical processors.</param>
    /// <returns>The counts; Unknown when the system listed no core.</returns>
    public static CoreCounts FromCores(IReadOnlyCollection<ProcessorCore> cores)
    {
        ArgumentNullException.ThrowIfNull(cores);
        return cores.Count == 0
            ? Unknown("The system listed no processor core.")
            : new CoreCounts(
                new MachineFact<int>(cores.Count),
                new MachineFact<int>(cores.Sum(core => core.Threads)),
                new MachineFact<ImmutableArray<int>>([.. cores.GroupBy(core => core.Class).OrderBy(kind => kind.Key).Select(kind => kind.Count())]));
    }

    /// <summary>The counts of a processor the system could not describe.</summary>
    /// <param name="reason">Why there are no counts.</param>
    /// <returns>The counts, each Unknown with the reason.</returns>
    public static CoreCounts Unknown(string reason) => new(
        MachineFact.Unknown<int>(reason),
        MachineFact.Unknown<int>(reason),
        MachineFact.Unknown<ImmutableArray<int>>(reason));
}
