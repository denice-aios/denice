// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>One pcm the ALSA redirection saw opened: its handle, whether DENICE owns it, and the bytes one frame takes.</summary>
/// <param name="handle">The pcm's handle, made once.</param>
/// <param name="owned">Whether it is a DENICE playback pcm; otherwise a real capture pcm.</param>
internal sealed class AlsaEnginePcmState(AlsaEnginePcm handle, bool owned)
{
    /// <summary>Gets the pcm's handle.</summary>
    internal AlsaEnginePcm Handle { get; } = handle;

    /// <summary>Gets a value indicating whether DENICE owns the pcm.</summary>
    internal bool Owned { get; } = owned;

    /// <summary>Gets or sets the bytes one interleaved frame takes, zero until set_params succeeds.</summary>
    internal int FrameBytes { get; set; }
}
