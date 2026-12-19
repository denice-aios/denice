// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.Windows.Recording;

/// <summary>
/// Converts the recording's interleaved float stereo blocks to 16-bit PCM, the Media Foundation AAC encoder's input format
/// on Windows (production-audio-core). Pure.
/// </summary>
internal static class Pcm16
{
    /// <summary>Converts one block into a reused buffer, growing it when the block is larger.</summary>
    /// <param name="interleaved">The interleaved float samples.</param>
    /// <param name="frames">The block's frames.</param>
    /// <param name="pcm">The conversion buffer, replaced by a larger one when needed.</param>
    /// <returns>The samples converted: <paramref name="frames"/> times the track's channels.</returns>
    internal static int Convert(float[] interleaved, int frames, ref short[] pcm)
    {
        ArgumentNullException.ThrowIfNull(interleaved);
        int count = checked(frames * IAudioTrackInput.Channels);
        if (pcm.Length < count)
        {
            pcm = new short[count];
        }

        for (int sample = 0; sample < count; sample++)
        {
            pcm[sample] = ToPcm16(interleaved[sample]);
        }

        return count;
    }

    /// <summary>Converts one float sample to 16-bit PCM, clamping to full scale.</summary>
    /// <param name="sample">The float sample, nominally in [-1, 1].</param>
    /// <returns>The 16-bit sample.</returns>
    internal static short ToPcm16(float sample) => (short)Math.Round(Math.Clamp(sample, -1f, 1f) * short.MaxValue);
}
