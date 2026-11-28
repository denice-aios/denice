// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Recording;

/// <summary>Copies the mixer's borrowed planar float audio into an owned interleaved block, shared by every recorder.</summary>
internal static class PlanarAudio
{
    /// <summary>Copies borrowed planar channels into one interleaved array.</summary>
    /// <param name="planarFloatPointers">One pointer per channel, each to <paramref name="frames"/> floats.</param>
    /// <param name="channels">The channel count.</param>
    /// <param name="frames">The frames per channel.</param>
    /// <returns>The interleaved samples, frame by frame.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "Reads the mixer's borrowed channel buffers, valid for the duration of the packet callback.")]
    internal static unsafe float[] Interleave(nint planarFloatPointers, int channels, int frames)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        ArgumentOutOfRangeException.ThrowIfNegative(frames);
        if (planarFloatPointers == 0)
        {
            throw new ArgumentNullException(nameof(planarFloatPointers));
        }

        var interleaved = new float[checked(frames * channels)];
        var planes = (float**)planarFloatPointers;
        for (int channel = 0; channel < channels; channel++)
        {
            float* source = planes[channel];
            for (int frame = 0; frame < frames; frame++)
            {
                interleaved[(frame * channels) + channel] = source[frame];
            }
        }

        return interleaved;
    }
}
