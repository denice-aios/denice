// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// Interleaved frames as a mixable format carries them (16-bit integer or 32-bit float) folded to the mixer's planar
/// stereo, for the redirected WASAPI clients and wave-out handles. Pure: no native call.
/// </summary>
internal static class PcmFrames
{
    /// <summary>Folds interleaved 16-bit or 32-bit float frames to planar stereo.</summary>
    /// <param name="interleaved">The interleaved frames' bytes.</param>
    /// <param name="channels">The channels per frame.</param>
    /// <param name="floating">Whether the samples are 32-bit float; otherwise they are 16-bit.</param>
    /// <param name="left">Receives the left channel; its length is the frame count.</param>
    /// <param name="right">Receives the right channel.</param>
    internal static void ToStereo(ReadOnlySpan<byte> interleaved, int channels, bool floating, Span<float> left, Span<float> right)
    {
        if (floating)
        {
            PcmMath.FloatToStereo(MemoryMarshal.Cast<byte, float>(interleaved), channels, left, right);
        }
        else
        {
            PcmMath.S16ToStereo(MemoryMarshal.Cast<byte, short>(interleaved), channels, left, right);
        }
    }
}
