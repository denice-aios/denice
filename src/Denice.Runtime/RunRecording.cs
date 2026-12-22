// Copyright (c) Denice.ai. All rights reserved.

using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Runtime;

/// <summary>
/// The recording of a diagnostics run launched with <c>--run.diagnosticsScript</c> (<see cref="IRunRecorder"/>). Recorded
/// (<c>--recording.outputPath</c>), stopping it ends the desktop run through the lookup's <see cref="IRunControl"/>, which stops the
/// recording's intake, finishes the MP4 and closes Denice; the stop completes once the desktop run has returned. Not
/// recorded, there is nothing to stop and Denice stays open (Tim, on the option: "It just runs BUT... CI WILL NEVER runn
/// it that way nor will any test.  That's a Human / AI run option."). One per process, registered in the assembly's
/// Register method: the launch opens it for its run before the run starts.
/// </summary>
internal sealed class RunRecording : IRunRecorder
{
    private Task? _desktopEnded;
    private bool _recorded;
    private int _stopped;

    /// <summary>
    /// Initializes a new instance of the <see cref="RunRecording"/> class, not recorded until it is opened. Made only in
    /// the assembly's Register method.
    /// </summary>
    internal RunRecording()
    {
    }

    /// <inheritdoc />
    /// <remarks>The first call asks the desktop run to end; a later one (the run's finally after the script's own
    /// finish) only waits for the same end.</remarks>
    public Task StopAsync()
    {
        if (!Volatile.Read(ref _recorded))
        {
            return Task.CompletedTask;
        }

        if (Interlocked.Exchange(ref _stopped, 1) == 0)
        {
            ServiceLookup.Get<IRunControl>().RequestEnd();
        }

        return _desktopEnded!;
    }

    /// <summary>Opens the recording for a run.</summary>
    /// <param name="recorded">Whether the run is recorded, so its stop ends the desktop run.</param>
    /// <param name="desktopEnded">Completes once the desktop run has returned, its recording finished.</param>
    internal void Open(bool recorded, Task desktopEnded)
    {
        _desktopEnded = desktopEnded;
        Volatile.Write(ref _recorded, recorded);
    }
}
