// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>Core Audio's float linear PCM stream format (<c>AudioStreamBasicDescription</c>): interleaved for the recording's
/// sample buffers, non-interleaved for the mixer's output unit and the browser streams' converters.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly struct AudioStreamFormat
{
    /// <summary>The format flags of packed, non-interleaved native float samples (kAudioFormatFlagsNativeFloatPacked |
    /// kAudioFormatFlagIsNonInterleaved).</summary>
    internal const uint FloatNonInterleavedFlags = 0x29;

    /// <summary>The linear PCM format identifier.</summary>
    internal const uint LinearPcm = 0x6C70636D;

    /// <summary>The format flags of packed, interleaved native float samples.</summary>
    internal const uint FloatInterleavedFlags = 9;

    /// <summary>Samples per second.</summary>
    internal readonly double SampleRate;

    /// <summary>Linear PCM four-character code.</summary>
    internal readonly uint Format;

    /// <summary>Float and packed format flags.</summary>
    internal readonly uint Flags;

    /// <summary>Bytes per packet.</summary>
    internal readonly uint BytesPerPacket;

    /// <summary>One frame per PCM packet.</summary>
    internal readonly uint FramesPerPacket;

    /// <summary>Bytes per frame.</summary>
    internal readonly uint BytesPerFrame;

    /// <summary>Number of channels.</summary>
    internal readonly uint Channels;

    /// <summary>Bits per floating-point sample.</summary>
    internal readonly uint Bits;

    /// <summary>Reserved ABI padding.</summary>
    internal readonly uint Reserved;

    /// <summary>Initializes a new instance of the <see cref="AudioStreamFormat"/> struct: interleaved float PCM.</summary>
    /// <param name="sampleRate">The samples per second.</param>
    /// <param name="channels">The channel count.</param>
    internal AudioStreamFormat(int sampleRate, int channels)
        : this(sampleRate, FloatInterleavedFlags, checked((uint)channels * 4), (uint)channels)
    {
    }

    private AudioStreamFormat(double sampleRate, uint flags, uint bytesPerFrame, uint channels)
    {
        SampleRate = sampleRate;
        Format = LinearPcm;
        Flags = flags;
        BytesPerPacket = bytesPerFrame;
        FramesPerPacket = 1;
        BytesPerFrame = bytesPerFrame;
        Channels = channels;
        Bits = 32;
        Reserved = 0;
    }

    /// <summary>Gets packed, non-interleaved float PCM: one 4-byte sample per buffer and frame.</summary>
    /// <param name="sampleRate">The samples per second.</param>
    /// <param name="channels">The channel count.</param>
    /// <returns>The format.</returns>
    internal static AudioStreamFormat FloatNonInterleaved(double sampleRate, int channels) =>
        new(sampleRate, FloatNonInterleavedFlags, 4, (uint)channels);
}
