// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Engine;

/// <summary>
/// The one status door (<see cref="IStatus"/>, status engineering design S1 and S2). A report of a part's new state
/// replaces the snapshot under a lock and writes its one run-output line,
/// <c>status part=&lt;name&gt; state=&lt;up|down&gt; reason="&lt;why&gt;" ms=&lt;elapsed&gt;</c>, in the startup lines'
/// shape and counted from the same zero (<see cref="CountFrom"/>); a report of the state the part is already in is
/// ignored. Reads take the snapshot without a lock. One per process, made only in the assembly's Register method.
/// </summary>
internal sealed class PartStatus : IStatus
{
    private static readonly FrozenSet<string> Names = IStatus.Parts.ToFrozenSet(StringComparer.Ordinal);

    private readonly Lock _gate = new();
    private ImmutableDictionary<string, PartState> _states = ImmutableDictionary.Create<string, PartState>(StringComparer.Ordinal);
    private long _zero;

    /// <summary>
    /// Initializes a new instance of the <see cref="PartStatus"/> class: no part has reported, and its lines count from now
    /// until <see cref="CountFrom"/> gives the run's zero. Made only in the assembly's Register method.
    /// </summary>
    internal PartStatus() => _zero = ServiceLookup.Get<TimeProvider>().GetTimestamp();

    /// <inheritdoc />
    public bool AnyDown => Volatile.Read(ref _states).ContainsValue(PartState.Down);

    /// <inheritdoc />
    public void Report(string part, PartState state, string reason)
    {
        Check(part);
        ArgumentException.ThrowIfNullOrEmpty(reason);
        lock (_gate)
        {
            if (_states.TryGetValue(part, out PartState now) && now == state)
            {
                return;
            }

            Volatile.Write(ref _states, _states.SetItem(part, state));
            long milliseconds = (long)ServiceLookup.Get<TimeProvider>().GetElapsedTime(Volatile.Read(ref _zero)).TotalMilliseconds;
            string word = IStatus.Word(state);
            ServiceLookup.Get<IConsole>().WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"status part={part} state={word} reason={RunOutputText.Quoted(reason)} ms={milliseconds}"));
        }
    }

    /// <inheritdoc />
    public MachineFact<PartState> Read(string part)
    {
        Check(part);
        return Volatile.Read(ref _states).TryGetValue(part, out PartState state)
            ? new MachineFact<PartState>(state)
            : new MachineFact<PartState>(MachineFactState.Unknown, $"{part} has not reported yet.");
    }

    /// <summary>Counts the lines' milliseconds from the run's zero, the one its startup lines count from.</summary>
    /// <param name="zero">The clock timestamp the run counts from.</param>
    internal void CountFrom(long zero) => Volatile.Write(ref _zero, zero);

    private static void Check(string part)
    {
        ArgumentNullException.ThrowIfNull(part);
        if (!Names.Contains(part))
        {
            throw new ArgumentException($"{part} is not a part; the parts are {string.Join(", ", IStatus.Parts)}.", nameof(part));
        }
    }
}
