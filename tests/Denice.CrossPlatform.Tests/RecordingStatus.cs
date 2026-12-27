// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A test status door: it records every report in its <see cref="StatusLog"/>, reads back each part's latest state, and
/// completes every wait for a Down part on a Down report. Thread-safe.
/// </summary>
internal sealed class RecordingStatus : IStatus
{
    private readonly StatusLog _log;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, PartState> _states = new(StringComparer.Ordinal);
    private readonly List<TaskCompletionSource> _waiters = [];

    private RecordingStatus(StatusLog log) => _log = log;

    /// <inheritdoc />
    public bool AnyDown
    {
        get
        {
            lock (_gate)
            {
                return _states.ContainsValue(PartState.Down);
            }
        }
    }

    /// <inheritdoc />
    public void Report(string part, PartState state, string reason)
    {
        TaskCompletionSource[] released = [];
        lock (_gate)
        {
            _states[part] = state;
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

        _log.Add($"{part} {IStatus.Word(state)} {reason}");
    }

    /// <inheritdoc />
    public MachineFact<PartState> Read(string part)
    {
        lock (_gate)
        {
            return _states.TryGetValue(part, out PartState state)
                ? new MachineFact<PartState>(state)
                : new MachineFact<PartState>(MachineFactState.Unknown, $"{part} has not reported yet.");
        }
    }

    /// <inheritdoc />
    public Task WhenAnyDownAsync(CancellationToken stopping)
    {
        var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_states.ContainsValue(PartState.Down))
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

    /// <summary>Creates a door that records into <paramref name="log"/>.</summary>
    /// <param name="log">Where the reports go.</param>
    /// <returns>The door.</returns>
    internal static IStatus Create(StatusLog log) => new RecordingStatus(log);
}
