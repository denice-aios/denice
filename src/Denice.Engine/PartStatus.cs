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
/// shape and counted from the same zero (the run's clock, <see cref="IRunClock"/>); a report of the state the part is
/// already in is ignored. Reads take the snapshot without a lock. A wait for any part to be Down is put in place under the
/// same lock that changes the states, so a Down report completes every wait in place (outside the lock) and none is missed
/// or kept. One per process, made only in the assembly's Register method.
/// </summary>
internal sealed class PartStatus : IStatus
{
    private static readonly FrozenSet<string> Names = IStatus.Parts.ToFrozenSet(StringComparer.Ordinal);

    private readonly Lock _gate = new();
    private readonly HashSet<TaskCompletionSource> _waiters = [];
    private ImmutableDictionary<string, PartState> _states = ImmutableDictionary.Create<string, PartState>(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="PartStatus"/> class: no part has reported, and the run's clock counts
    /// from now at the latest, until the run's start gives its zero. Made only in the assembly's Register method.
    /// </summary>
    internal PartStatus() => _ = ServiceLookup.Get<IRunClock>().Milliseconds;

    /// <inheritdoc />
    public bool AnyDown => Volatile.Read(ref _states).ContainsValue(PartState.Down);

    /// <summary>Gets how many waits for a Down part are in place, for the check that every one is let go.</summary>
    internal int Waiting
    {
        get
        {
            lock (_gate)
            {
                return _waiters.Count;
            }
        }
    }

    /// <inheritdoc />
    public void Report(string part, PartState state, string reason)
    {
        Check(part);
        ArgumentException.ThrowIfNullOrEmpty(reason);
        TaskCompletionSource[] released = [];
        lock (_gate)
        {
            if (_states.TryGetValue(part, out PartState now) && now == state)
            {
                return;
            }

            Volatile.Write(ref _states, _states.SetItem(part, state));
            long milliseconds = ServiceLookup.Get<IRunClock>().Milliseconds;
            string word = IStatus.Word(state);
            ServiceLookup.Get<IConsole>().WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"status part={part} state={word} reason={RunOutputText.Quoted(reason)} ms={milliseconds}"));
            if (state == PartState.Down)
            {
                released = [.. _waiters];
                _waiters.Clear();
            }
        }

        foreach (TaskCompletionSource waiter in released)
        {
            waiter.TrySetResult();
        }
    }

    /// <inheritdoc />
    public Task WhenAnyDownAsync(CancellationToken stopping)
    {
        if (stopping.IsCancellationRequested)
        {
            return Task.FromCanceled(stopping);
        }

        var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (AnyDown)
            {
                return Task.CompletedTask;
            }

            _waiters.Add(waiter);
        }

        CancellationTokenRegistration removal = stopping.Register(() =>
        {
            lock (_gate)
            {
                _waiters.Remove(waiter);
            }

            waiter.TrySetCanceled(stopping);
        });
        _ = waiter.Task.ContinueWith(_ => removal.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return waiter.Task;
    }

    /// <inheritdoc />
    public MachineFact<PartState> Read(string part)
    {
        Check(part);
        return Volatile.Read(ref _states).TryGetValue(part, out PartState state)
            ? new MachineFact<PartState>(state)
            : new MachineFact<PartState>(MachineFactState.Unknown, $"{part} has not reported yet.");
    }

    private static void Check(string part)
    {
        ArgumentNullException.ThrowIfNull(part);
        if (!Names.Contains(part))
        {
            throw new ArgumentException($"{part} is not a part; the parts are {string.Join(", ", IStatus.Parts)}.", nameof(part));
        }
    }
}
