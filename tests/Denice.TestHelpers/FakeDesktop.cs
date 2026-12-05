// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Drawing;
using Denice.Abstractions.Contracts;

namespace Denice.TestHelpers;

/// <summary>Returns a selected desktop outcome without opening a native window.</summary>
public sealed class FakeDesktop : IPlatformDesktop
{
    private readonly int exit;
    private readonly Action<IStartupTimeline, IRunControl>? during;

    private FakeDesktop(int exit, string? recordingError, string? audioError, Action<IStartupTimeline, IRunControl>? during)
    {
        this.exit = exit;
        this.during = during;
        LastRecordingError = recordingError;
        LastAudioError = audioError;
    }

    /// <inheritdoc />
    public string? LastRecordingError { get; }

    /// <inheritdoc />
    public string? LastAudioError { get; }

    /// <inheritdoc />
    public string LastFrameStatistics => "desktop test completed";

    /// <summary>Creates a desktop result for command-level tests.</summary>
    /// <param name="exit">The result returned by the desktop loop.</param>
    /// <param name="recordingError">The optional recording failure after startup.</param>
    /// <param name="audioError">The optional browser audio failure of the run.</param>
    /// <param name="during">What happens while the run is open, after ready: it may record the boot show's end on the
    /// start's timeline, and ask the run to end; null for nothing.</param>
    /// <returns>The fake desktop capability.</returns>
    public static IPlatformDesktop Create(int exit, string? recordingError, string? audioError = null, Action<IStartupTimeline, IRunControl>? during = null) =>
        new FakeDesktop(exit, recordingError, audioError, during);

    /// <summary>Reports the screen ready on the start's timeline at once, runs <c>during</c>, then returns the selected outcome.</summary>
    /// <inheritdoc />
    public int Run(IApplicationSession application, IStartupTimeline startup, string? recordingPath, double? durationSeconds, IRunControl control, TimeProvider clock, string browserCachePath, int browserDebugPort, TimeSpan browserGpuCopyTimeout, Size? recordingSize)
    {
        ArgumentNullException.ThrowIfNull(startup);
        ArgumentNullException.ThrowIfNull(control);
        startup.Ready();
        during?.Invoke(startup, control);
        return exit;
    }
}
