// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>The mixing of every Linux stream registered with the mixer: each is a <see cref="RedirectedStream"/>'s <see cref="LinuxMixerStream"/>.</summary>
internal sealed class LinuxRedirectedSource : IRedirectedSource
{
    /// <summary>Initializes a new instance of the <see cref="LinuxRedirectedSource"/> class; made only in
    /// <see cref="Registration.Register"/>.</summary>
    internal LinuxRedirectedSource()
    {
    }

    /// <inheritdoc />
    [AllocationFree]
    public void MixInto(Handle source, Span<float> left, Span<float> right, long hostNanoseconds, long cycle)
    {
        if (source is not LinuxMixerStream { Value: var stream })
        {
            throw new InvalidCastException("Linux mixes only its own streams.");
        }

        stream.MixInto(left, right, hostNanoseconds, cycle);
    }
}
