// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// One Linux stream the mixer pulls (a redirected Chromium playback handle or stream, or a captured speech sink): its
/// <see cref="MixerHandle"/> is what <see cref="IMixer.Register"/> takes. The registered <see cref="LinuxRedirectedSource"/>
/// mixes it on the mixer's render thread through <see cref="MixInto"/>.
/// </summary>
internal abstract class RedirectedStream
{
    /// <summary>Initializes a new instance of the <see cref="RedirectedStream"/> class, with its one mixer handle.</summary>
    protected RedirectedStream() => MixerHandle = new LinuxMixerStream(this);

    /// <summary>Gets the stream's one handle in the mixer, which joins and leaves it.</summary>
    internal LinuxMixerStream MixerHandle { get; }

    /// <summary>Adds the stream's next cycle into the mix, on the mixer's render thread.</summary>
    /// <param name="left">The left channel of the cycle.</param>
    /// <param name="right">The right channel of the cycle.</param>
    /// <param name="hostNanoseconds">The cycle's host time in nanoseconds.</param>
    /// <param name="cycle">The cycle number.</param>
    [AllocationFree]
    internal abstract void MixInto(Span<float> left, Span<float> right, long hostNanoseconds, long cycle);
}
