// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>Audio redirection proof: copies CEF's captured audio packet out of its borrowed native channel buffers.</summary>
internal static class CefAudioPlanes
{
    /// <summary>Copies one packet into an owned planar block while CEF's buffers are still valid.</summary>
    /// <param name="data">CEF's borrowed array of one float pointer per channel.</param>
    /// <param name="channels">The channel count.</param>
    /// <param name="frames">The frames per channel.</param>
    /// <returns>The planar samples, channel by channel: channel c is the <paramref name="frames"/> samples from c × frames.</returns>
    internal static float[] Copy(nint data, int channels, int frames)
    {
        var planar = new float[channels * frames];
        for (int channel = 0; channel < channels; channel++)
        {
            Marshal.Copy(Marshal.ReadIntPtr(data, channel * nint.Size), planar, channel * frames, frames);
        }

        return planar;
    }
}
