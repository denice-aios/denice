// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Audio;

/// <summary>
/// One stream the mixer pulls: an OS's redirected browser stream, or captured speech. The stream itself is what joins and
/// leaves the mixer (<see cref="IMixer.Register"/>, <see cref="IMixer.Unregister"/>), and it has left by the end of its
/// own Dispose; the mixer holds it by reference and mixes it on the render thread.
/// </summary>
public interface IMixerSource
{
    /// <summary>
    /// Real-time thread, called only while the mixer holds this source's claim: adds this cycle's 48 kHz stereo frames
    /// into the buffers. A source with nothing to give adds nothing.
    /// </summary>
    /// <param name="left">The left channel to add into.</param>
    /// <param name="right">The right channel to add into.</param>
    /// <param name="hostNanoseconds">The cycle's output time on the host clock.</param>
    /// <param name="cycle">The mixer cycle index.</param>
    void MixInto(Span<float> left, Span<float> right, long hostNanoseconds, long cycle);
}
