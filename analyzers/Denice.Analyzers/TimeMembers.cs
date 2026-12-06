// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// The single source of truth for what the time rules call the clock and the ambient clock reads. The clock is
/// <c>System.TimeProvider</c>: DN0015 bans acquiring it directly, the service rules count it (and anything derived from
/// it) as a service, and DN0042 bans a test getting it from the lookup. <c>Environment.TickCount</c> and
/// <c>TickCount64</c> read the ambient clock, so the time rule (DN0015) claims them and the environment rule (DN0012)
/// excludes them; both rules read this one owner rather than spelling the member set twice.
/// </summary>
internal static class TimeMembers
{
    /// <summary>
    /// The simple name of the clock type, <c>System.TimeProvider</c>. The single owner of this value.
    /// </summary>
    internal const string TimeProviderName = "TimeProvider";

    /// <summary>
    /// The <c>System.Environment</c> member names that read the ambient clock — <c>TickCount</c> and
    /// <c>TickCount64</c> — which DN0015 owns and DN0012 excludes.
    /// </summary>
    private static readonly ImmutableHashSet<string> EnvironmentClockMemberNames = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "TickCount",
        "TickCount64");

    /// <summary>
    /// Gets a value indicating whether <paramref name="member"/> is a <c>System.Environment</c> clock member
    /// (<c>TickCount</c> or <c>TickCount64</c>) that DN0015 owns and DN0012 excludes.
    /// </summary>
    /// <param name="member">The referenced member.</param>
    /// <returns><see langword="true"/> when the member name is an environment clock member name.</returns>
    internal static bool IsEnvironmentClockMember(ISymbol member) => EnvironmentClockMemberNames.Contains(member.Name);

    /// <summary>
    /// Gets a value indicating whether <paramref name="type"/> is exactly the clock type <c>System.TimeProvider</c>.
    /// </summary>
    /// <param name="type">The type to test.</param>
    /// <returns><see langword="true"/> when the type is <c>System.TimeProvider</c>.</returns>
    internal static bool IsTimeProvider(ITypeSymbol? type) =>
        WellKnownType.Is(type as INamedTypeSymbol, KnownNamespaces.System, TimeProviderName);

    /// <summary>
    /// Gets a value indicating whether <paramref name="type"/> is a clock: <c>System.TimeProvider</c> or any type derived
    /// from it, such as a <c>FakeTimeProvider</c>.
    /// </summary>
    /// <param name="type">The type to test.</param>
    /// <returns><see langword="true"/> when the type is <c>System.TimeProvider</c> or derives from it.</returns>
    internal static bool IsClock(ITypeSymbol? type)
    {
        for (ITypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (IsTimeProvider(current))
            {
                return true;
            }
        }

        return false;
    }
}
