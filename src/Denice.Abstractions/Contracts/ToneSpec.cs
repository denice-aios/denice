// Copyright (c) Denice.ai. All rights reserved.

using System;

namespace Denice.Abstractions.Contracts;

/// <summary>
/// One sine tone the page plays (<see cref="IBrowserDiagnostics.ToneAsync"/>, <c>diagnostics.audio.tone</c>): on a fresh
/// 48 kHz audio context that is closed once the tone's source has ended.
/// </summary>
/// <param name="Name">The tone's name, which its evidence carries.</param>
/// <param name="FrequencyHz">The tone's frequency: greater than 0 and below the 24 kHz Nyquist limit.</param>
/// <param name="Seconds">How long the tone sounds: greater than zero.</param>
/// <param name="Level">The tone's amplitude: greater than 0 and at most 1.</param>
/// <param name="Channel">The channel it plays on.</param>
/// <param name="Timeout">How long the whole operation may take: the context's activation, the scheduling, the source's end
/// and the context's close.</param>
public sealed record ToneSpec(
    string Name, double FrequencyHz, TimeSpan Seconds,
    double Level, AudioChannel Channel, TimeSpan Timeout);
