// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Browser;

/// <summary>
/// The one owner of the CEF library (native owner table row <c>libcef</c>): it loads the native CEF runtime each OS deploys
/// and binds the CEF binding to it, the same way on every OS, and reads the memory CEF lends a handler for one call.
/// </summary>
internal interface ICefRuntimeLoader
{
    /// <summary>Loads the deployed native CEF library, binds the CEF binding's imports to it and loads the CEF runtime; once per process.</summary>
    void Load();

    /// <summary>
    /// Copies one audio packet CEF lends <c>CefAudioHandler.OnAudioStreamPacket</c>, one borrowed float pointer per
    /// channel and valid only during that call, into planar samples.
    /// </summary>
    /// <param name="data">CEF's per-channel pointers.</param>
    /// <param name="channels">The channels.</param>
    /// <param name="frames">The frames per channel.</param>
    /// <param name="planar">Receives channel after channel, <paramref name="frames"/> samples each.</param>
    void CopyAudioPlanes(nint data, int channels, int frames, Span<float> planar);
}
