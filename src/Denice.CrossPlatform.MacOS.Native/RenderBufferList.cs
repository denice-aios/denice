// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// Non-interleaved float channel buffers a render callback writes into, preallocated on the control thread and pinned for
/// their lifetime, so the render thread neither allocates nor copies: <see cref="AudioToolbox"/> points a Core Audio
/// <c>AudioBufferList</c> straight at them, and every other class reads them as spans. Each channel starts on a 16-byte
/// boundary (<see cref="AudioToolbox.ChannelAlignment"/>): Chromium's render callback wraps the buffers in its AudioBus,
/// which requires that alignment and stops the process otherwise (CHECK in AudioBus::SetChannelData). A pinned array's
/// data is only 8-byte aligned, so each channel is a window into a slightly larger pinned array.
/// </summary>
public sealed class RenderBufferList
{
    private readonly float[][] _storage;
    private readonly int[] _starts;

    /// <summary>Initializes a new instance of the <see cref="RenderBufferList"/> class.</summary>
    /// <param name="channels">The channel count, 1 or more.</param>
    /// <param name="frames">The largest frame count one render may fill.</param>
    public RenderBufferList(int channels, int frames)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(frames, 1);
        Capacity = frames;
        _storage = new float[channels][];
        _starts = new int[channels];
        for (int channel = 0; channel < channels; channel++)
        {
            _storage[channel] = GC.AllocateArray<float>(frames + (AudioToolbox.ChannelAlignment / sizeof(float)) - 1, pinned: true);
            _starts[channel] = AudioToolbox.AlignedStart(_storage[channel]);
        }

        // AudioBufferList: a 4-byte count padded to 8, then one 16-byte AudioBuffer per channel.
        Header = GC.AllocateArray<long>(1 + (2 * channels), pinned: true);
    }

    /// <summary>Gets the channel count.</summary>
    public int Channels => _storage.Length;

    /// <summary>Gets the largest frame count one render may fill.</summary>
    public int Capacity { get; }

    /// <summary>Gets the pinned AudioBufferList the owner points at the channels.</summary>
    internal long[] Header { get; }

    /// <summary>Gets one channel's samples.</summary>
    /// <param name="channel">The channel index.</param>
    /// <returns>The channel's aligned, pinned samples.</returns>
    [AllocationFree]
    public Span<float> Channel(int channel) => _storage[channel].AsSpan(_starts[channel], Capacity);

    /// <summary>Gets the pinned array that holds one channel, for the owner to address.</summary>
    /// <param name="channel">The channel index.</param>
    /// <returns>The pinned array.</returns>
    internal float[] Storage(int channel) => _storage[channel];

    /// <summary>Gets the index in <see cref="Storage"/> where one channel's aligned samples start.</summary>
    /// <param name="channel">The channel index.</param>
    /// <returns>The start index.</returns>
    internal int Start(int channel) => _starts[channel];
}
