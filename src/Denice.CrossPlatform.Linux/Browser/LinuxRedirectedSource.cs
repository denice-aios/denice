// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>The mixing of every Linux stream registered with the mixer: each is a <see cref="RedirectedStream"/>.</summary>
internal sealed class LinuxRedirectedSource : IRedirectedSource
{
    /// <summary>Initializes a new instance of the <see cref="LinuxRedirectedSource"/> class; made only in
    /// <see cref="Registration.Register"/>.</summary>
    internal LinuxRedirectedSource()
    {
    }

    /// <inheritdoc />
    public void MixInto(MixerSource source, Span<float> left, Span<float> right, long hostNanoseconds, long cycle) =>
        ((RedirectedStream)source).MixInto(left, right, hostNanoseconds, cycle);
}
