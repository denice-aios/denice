// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;

namespace Denice.Abstractions.Contracts;

/// <summary>
/// A sequence of sounds the page schedules on one audio context's clock (<see cref="IBrowserDiagnostics.SequenceAsync"/>,
/// <c>diagnostics.audio.sequence</c>): every segment against one captured <c>currentTime</c>.
/// </summary>
/// <param name="Name">The sequence's name, which its evidence carries.</param>
/// <param name="Context">The name of the execution's audio context it plays on.</param>
/// <param name="Open">Whether it opens that context, a fresh 48 kHz one (the execution must not own the name yet), or
/// plays on the one the execution already owns under the name.</param>
/// <param name="KeepOpen">Whether the context stays open after every segment's source has ended.</param>
/// <param name="Segments">The segments: at least one, each name once.</param>
/// <param name="Timeout">How long the whole operation may take: the context's activation, the scheduling, every source's
/// end and the context's close.</param>
public sealed record AudioSequence(
    string Name, string Context, bool Open, bool KeepOpen,
    IReadOnlyList<AudioSegment> Segments, TimeSpan Timeout);
