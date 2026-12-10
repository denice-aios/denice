// Copyright (c) Denice.ai. All rights reserved.

using System.Threading;
using System.Threading.Tasks;

namespace Denice.Updates;

/// <summary>
/// The restart signal for the update loop's waits: <see cref="UpdateSettingsListener"/> raises it when
/// <c>updates.checkIntervalHours</c> or <c>updates.enabled</c> changes, and every wait under way then starts again with the
/// settings as they now are. It is registered in Updates' <see cref="Registration"/>; the loop and the listener fetch it at
/// use and never store it.
/// </summary>
internal sealed class UpdateWaits
{
    private readonly Lock gate = new();
    private TaskCompletionSource restarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Initializes a new instance of the <see cref="UpdateWaits"/> class.</summary>
    internal UpdateWaits()
    {
    }

    /// <summary>Gets a task that completes at the next <see cref="Restart"/>. Take it before reading the settings a wait
    /// uses, so a change made after that read is never missed.</summary>
    internal Task Restarted
    {
        get
        {
            lock (gate)
            {
                return restarted.Task;
            }
        }
    }

    /// <summary>Starts every wait under way again.</summary>
    internal void Restart()
    {
        TaskCompletionSource raised;
        lock (gate)
        {
            raised = restarted;
            restarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        raised.TrySetResult();
    }
}
