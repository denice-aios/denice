// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Recording;

/// <summary>Copies the mixer's borrowed planar float audio into an owned interleaved block, shared by every recorder.</summary>
internal static class PlanarAudio
{
    /// <summary>Copies borrowed planar channels into one interleaved array.</summary>
    /// <param name="planarSamples">The planar samples, channel by channel: channel c is the <paramref name="frames"/> samples
    /// from c × frames.</param>
    /// <param name="channels">The channel count.</param>
    /// <param name="frames">The frames per channel.</param>
    /// <returns>The interleaved samples, frame by frame.</returns>
    /// <exception cref="ArgumentException"><paramref name="planarSamples"/> holds fewer than channels × frames samples.</exception>
    internal static float[] Interleave(ReadOnlySpan<float> planarSamples, int channels, int frames)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        ArgumentOutOfRangeException.ThrowIfNegative(frames);
        int samples = checked(frames * channels);
        if (planarSamples.Length < samples)
        {
            throw new ArgumentException($"{samples} planar samples are required; {planarSamples.Length} were given.", nameof(planarSamples));
        }

        var interleaved = new float[samples];
        for (int channel = 0; channel < channels; channel++)
        {
            ReadOnlySpan<float> source = planarSamples.Slice(channel * frames, frames);
            for (int frame = 0; frame < frames; frame++)
            {
                interleaved[(frame * channels) + channel] = source[frame];
            }
        }

        return interleaved;
    }
}
