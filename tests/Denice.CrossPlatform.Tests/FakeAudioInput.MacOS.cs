// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.Tests;

/// <summary>The recording's audio input with no AAC encoder: it records each block written and the end.</summary>
internal sealed class FakeAudioInput : IAudioTrackInput
{
    public bool IsReady => Ready;

    internal bool Ready { get; set; } = true;

    internal List<AudioBlock> Writes { get; } = [];

    internal bool Ended { get; private set; }

    public void Write(float[] interleaved, int frames, long samplePosition) =>
        Writes.Add(new AudioBlock(samplePosition, frames, interleaved.AsSpan(0, frames * 2).IndexOfAnyExcept(0f) < 0));

    public void Complete() => Ended = true;

    /// <summary>One block written.</summary>
    /// <param name="Position">Its first sample frame.</param>
    /// <param name="Frames">Its frames.</param>
    /// <param name="Silent">Whether every sample was zero.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct AudioBlock(long Position, int Frames, bool Silent);
}
