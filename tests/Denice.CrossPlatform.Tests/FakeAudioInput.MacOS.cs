// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.MacOS.Recording;

namespace Denice.CrossPlatform.Tests;

/// <summary>An AAC input with no encoder: it records every block written, scripts readiness, and records its end.</summary>
internal sealed class FakeAudioInput : IEncodedAudioInput
{
    /// <inheritdoc />
    public bool IsReady => Ready;

    internal bool Ready { get; set; } = true;

    internal List<AudioBlock> Writes { get; } = [];

    internal bool Ended { get; private set; }

    internal bool IsDisposed { get; private set; }

    /// <inheritdoc />
    public void Write(float[] interleaved, int frames, long samplePosition) =>
        Writes.Add(new AudioBlock(samplePosition, frames, interleaved.AsSpan(0, frames * 2).IndexOfAnyExcept(0f) < 0));

    /// <inheritdoc />
    public void End() => Ended = true;

    /// <inheritdoc />
    public void Dispose() => IsDisposed = true;

    /// <summary>One block written to the track.</summary>
    /// <param name="Position">The first sample's position.</param>
    /// <param name="Frames">The stereo frames.</param>
    /// <param name="Silent">Whether every sample is zero.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct AudioBlock(long Position, int Frames, bool Silent);
}
