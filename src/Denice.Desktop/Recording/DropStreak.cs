// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;

namespace Denice.Desktop.Recording;

/// <summary>
/// One run of frames the recording dropped because the encoder was busy, as its drop trace gives it: the pipeline's state
/// when it started, the moment it started on the run's clock, and how many frames it dropped. Played by the frames thread.
/// </summary>
internal sealed class DropStreak
{
    private readonly string _started;
    private readonly long _milliseconds;
    private int _frames;

    /// <summary>Initializes a new instance of the <see cref="DropStreak"/> class, with no frame dropped yet.</summary>
    /// <param name="started">The pipeline's state when the run started.</param>
    /// <param name="milliseconds">When it started, on the run's clock.</param>
    internal DropStreak(string started, long milliseconds)
    {
        _started = started;
        _milliseconds = milliseconds;
    }

    /// <inheritdoc />
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{_started}; run ms={_milliseconds}, frames dropped in a row={_frames}");

    /// <summary>One more frame of the run was dropped.</summary>
    internal void Dropped() => _frames++;
}
