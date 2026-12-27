// Copyright (c) Denice.ai. All rights reserved.

using System;

namespace Denice.Abstractions.Contracts;

/// <summary>One segment of a Diagnostics sound sequence (<see cref="AudioSequence"/>).</summary>
/// <param name="Name">The segment's name, unique in its sequence.</param>
/// <param name="Waveform">The segment's waveform.</param>
/// <param name="Offset">When it starts after the sequence's one captured context time: zero or more.</param>
/// <param name="Seconds">How long it sounds: greater than zero.</param>
/// <param name="Level">Its amplitude: greater than 0 and at most 1.</param>
/// <param name="Channel">The channel it plays on.</param>
/// <param name="FrequencyHz">The sine's frequency, greater than 0 and below the 24 kHz Nyquist limit; given only for
/// <see cref="AudioWaveform.Sine"/>, and <see langword="null"/> for a ramp.</param>
public sealed record AudioSegment(
    string Name, AudioWaveform Waveform, TimeSpan Offset,
    TimeSpan Seconds, double Level, AudioChannel Channel,
    double? FrequencyHz);
