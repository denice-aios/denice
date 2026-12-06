// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Audio;

/// <summary>
/// One redirected browser stream as the mixer holds it: plain state (a Chromium AUHAL unit's stream on macOS, a DENICE
/// IAudioClient or wave-out handle on Windows, a redirected PulseAudio or ALSA stream on Linux), from which each OS's
/// stream state derives. It implements no service: the OS's registered <see cref="IRedirectedSource"/> mixes it.
/// </summary>
internal class MixerSource
{
    /// <summary>Initializes a new instance of the <see cref="MixerSource"/> class, for an OS's stream state.</summary>
    protected MixerSource()
    {
    }
}
