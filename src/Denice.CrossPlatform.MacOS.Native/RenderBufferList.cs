// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// Non-interleaved float channel buffers a render callback writes into, preallocated on the control thread and pinned for
/// their lifetime, so the render thread neither allocates nor copies: <see cref="AudioToolbox"/> points a Core Audio
/// <c>AudioBufferList</c> straight at them, and every other class reads them as managed arrays.
/// </summary>
internal sealed class RenderBufferList
{
    private readonly float[][] _channels;

    /// <summary>Initializes a new instance of the <see cref="RenderBufferList"/> class.</summary>
    /// <param name="channels">The channel count, 1 or more.</param>
    /// <param name="frames">The largest frame count one render may fill.</param>
    internal RenderBufferList(int channels, int frames)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(frames, 1);
        _channels = new float[channels][];
        for (int channel = 0; channel < channels; channel++)
        {
            _channels[channel] = GC.AllocateArray<float>(frames, pinned: true);
        }

        // AudioBufferList: a 4-byte count padded to 8, then one 16-byte AudioBuffer per channel.
        Header = GC.AllocateArray<long>(1 + (2 * channels), pinned: true);
    }

    /// <summary>Gets the channel count.</summary>
    internal int Channels => _channels.Length;

    /// <summary>Gets the largest frame count one render may fill.</summary>
    internal int Capacity => _channels[0].Length;

    /// <summary>Gets the pinned AudioBufferList the owner points at the channels.</summary>
    internal long[] Header { get; }

    /// <summary>Gets one channel's samples.</summary>
    /// <param name="channel">The channel index.</param>
    /// <returns>The channel's pinned samples.</returns>
    internal float[] Channel(int channel) => _channels[channel];
}
