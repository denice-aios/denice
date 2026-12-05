// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Audio;

/// <summary>
/// How one OS mixes its redirected browser streams: each OS registers its one as a shared service in its
/// PlatformServices.Register, and the mixer gets it once per render cycle. A stream's own state is the
/// <see cref="MixerSource"/> the OS registered with the mixer (<see cref="MixerCore.Register"/>).
/// </summary>
internal interface IRedirectedSource
{
    /// <summary>
    /// Real-time thread, called only while the mixer holds this source's claim: adds this cycle's 48 kHz stereo frames
    /// of <paramref name="source"/> into the buffers. A source with nothing to give adds nothing.
    /// </summary>
    /// <param name="source">The stream's state, one the OS registered with the mixer.</param>
    /// <param name="left">The left channel to add into.</param>
    /// <param name="right">The right channel to add into.</param>
    /// <param name="hostNanoseconds">The cycle's output time on the host clock.</param>
    /// <param name="cycle">The mixer cycle index.</param>
    void MixInto(MixerSource source, Span<float> left, Span<float> right, long hostNanoseconds, long cycle);
}
