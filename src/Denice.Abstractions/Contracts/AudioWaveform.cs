// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>The waveform of one segment of a Diagnostics sound sequence; a script writes <c>ramp</c> or <c>sine</c>.</summary>
public enum AudioWaveform
{
    /// <summary>
    /// Exactly 19,200 samples at 48 kHz, sample i of the selected channel level × (i + 1) / 19200 and the other channel zero;
    /// a segment longer than 0.4 seconds loops that buffer.
    /// </summary>
    Ramp,

    /// <summary>A sine at the segment's frequency.</summary>
    Sine,
}
