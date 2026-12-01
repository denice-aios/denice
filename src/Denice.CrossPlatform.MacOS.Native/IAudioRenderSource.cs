// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// One pull of a non-interleaved float audio source: in production a Chromium stream's render callback, reached through
/// <see cref="IAudioToolbox.Source"/>. The redirected streams and their converters pull through this, so they hold no
/// pointers and run against managed fakes.
/// </summary>
internal interface IAudioRenderSource
{
    /// <summary>Renders <paramref name="frames"/> frames into the first <paramref name="channels"/> channels.</summary>
    /// <param name="time">The time the source is given.</param>
    /// <param name="buffers">The channel buffers to fill.</param>
    /// <param name="channels">The channels to fill.</param>
    /// <param name="frames">The frames to fill, at most the buffers' capacity.</param>
    /// <returns>The OSStatus; anything but zero means the buffers hold no usable samples.</returns>
    int Render(AudioRenderTime time, RenderBufferList buffers, int channels, int frames);
}
