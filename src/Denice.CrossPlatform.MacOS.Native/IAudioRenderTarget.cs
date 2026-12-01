// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The render target of an output unit started through <see cref="IAudioToolbox.StartOutputUnit"/>: Core Audio's render
/// callback, on its real-time thread, translated to the cycle's time and stereo views of the device's buffers.
/// </summary>
internal interface IAudioRenderTarget
{
    /// <summary>Renders one cycle into the device's buffers. The views are valid only for this call.</summary>
    /// <param name="time">The cycle's AudioTimeStamp and host time.</param>
    /// <param name="left">The left channel; its length is the cycle's frames.</param>
    /// <param name="right">The right channel.</param>
    void Render(AudioRenderTime time, Span<float> left, Span<float> right);
}
