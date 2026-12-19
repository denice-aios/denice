// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop.Audio;

/// <summary>
/// How one OS mixes its redirected browser streams: each OS registers its one as a shared service in its
/// PlatformServices.Register, and the mixer gets it once per render cycle. A stream's own state is held by the
/// <see cref="Handle"/> the OS registered with the mixer (<see cref="IMixer.Register"/>).
/// </summary>
public interface IRedirectedSource
{
    /// <summary>
    /// Real-time thread, called only while the mixer holds this source's claim: adds this cycle's 48 kHz stereo frames
    /// of <paramref name="source"/> into the buffers. A source with nothing to give adds nothing.
    /// </summary>
    /// <param name="source">The handle to the stream's state, one the OS registered with the mixer.</param>
    /// <param name="left">The left channel to add into.</param>
    /// <param name="right">The right channel to add into.</param>
    /// <param name="hostNanoseconds">The cycle's output time on the host clock.</param>
    /// <param name="cycle">The mixer cycle index.</param>
    [AllocationFree]
    void MixInto(Handle source, Span<float> left, Span<float> right, long hostNanoseconds, long cycle);
}
