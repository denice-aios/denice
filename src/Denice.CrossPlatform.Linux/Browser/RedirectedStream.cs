// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// One Linux stream the mixer pulls (a redirected Chromium playback handle or stream, or a captured speech sink): what
/// <see cref="MixerCore.Register"/> takes. The registered <see cref="LinuxRedirectedSource"/> mixes it on the mixer's
/// render thread through <see cref="MixInto"/>.
/// </summary>
internal abstract class RedirectedStream : MixerSource
{
    /// <summary>Adds the stream's next cycle into the mix, on the mixer's render thread.</summary>
    /// <param name="left">The left channel of the cycle.</param>
    /// <param name="right">The right channel of the cycle.</param>
    /// <param name="hostNanoseconds">The cycle's host time in nanoseconds.</param>
    /// <param name="cycle">The cycle number.</param>
    internal abstract void MixInto(Span<float> left, Span<float> right, long hostNanoseconds, long cycle);
}
