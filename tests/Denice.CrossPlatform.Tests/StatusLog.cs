// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Every report a test status door (<see cref="RecordingStatus"/>) took, as <c>part state reason</c>, in order. Thread-safe:
/// reports arrive from the reporter's watching threads; <see cref="CountAsync"/> waits for a number of them.
/// </summary>
internal sealed class StatusLog
{
    private readonly Lock _gate = new();
    private readonly List<string> _reports = [];
    private TaskCompletionSource _added = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Gets the reports so far, each <c>part state reason</c>.</summary>
    internal IReadOnlyList<string> Reports
    {
        get
        {
            lock (_gate)
            {
                return [.. _reports];
            }
        }
    }

    /// <summary>Adds a report.</summary>
    /// <param name="report">The report, <c>part state reason</c>.</param>
    internal void Add(string report)
    {
        TaskCompletionSource added;
        lock (_gate)
        {
            _reports.Add(report);
            added = _added;
            _added = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        added.SetResult();
    }

    /// <summary>Waits until the reports number at least <paramref name="count"/>.</summary>
    /// <param name="count">How many reports to wait for.</param>
    /// <returns>A task that completes once there are that many.</returns>
    internal async Task CountAsync(int count)
    {
        while (true)
        {
            Task next;
            lock (_gate)
            {
                if (_reports.Count >= count)
                {
                    return;
                }

                next = _added.Task;
            }

            await next.ConfigureAwait(false);
        }
    }
}
