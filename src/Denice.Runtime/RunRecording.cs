// Copyright (c) Denice.ai. All rights reserved.

using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;

namespace Denice.Runtime;

/// <summary>
/// The recording of a diagnostics run launched with <c>--diagnostics-script</c> (<see cref="IRunRecorder"/>). Recorded
/// (<c>--record</c>), stopping it ends the desktop run, which stops the recording's intake, finishes the MP4 and closes
/// Denice; the stop completes once the desktop run has returned. Not recorded, there is nothing to stop and Denice stays
/// open (Tim, on the option: "It just runs BUT... CI WILL NEVER runn it that way nor will any test.  That's a Human / AI
/// run option.").
/// </summary>
internal sealed class RunRecording : IRunRecorder
{
    private readonly IRunControl? _control;
    private readonly Task _desktopEnded;
    private int _stopped;

    private RunRecording(IRunControl? control, Task desktopEnded)
    {
        _control = control;
        _desktopEnded = desktopEnded;
    }

    /// <summary>Creates the recording of a run.</summary>
    /// <param name="control">Ends the desktop run; null when the run is not recorded.</param>
    /// <param name="desktopEnded">Completes once the desktop run has returned, its recording finished.</param>
    /// <returns>The run's recording.</returns>
    public static IRunRecorder Create(IRunControl? control, Task desktopEnded) => new RunRecording(control, desktopEnded);

    /// <inheritdoc />
    /// <remarks>The first call asks the desktop run to end; a later one (the run's finally after the script's own
    /// finish) only waits for the same end.</remarks>
    public Task StopAsync()
    {
        if (_control is null)
        {
            return Task.CompletedTask;
        }

        if (Interlocked.Exchange(ref _stopped, 1) == 0)
        {
            _control.RequestEnd();
        }

        return _desktopEnded;
    }
}
