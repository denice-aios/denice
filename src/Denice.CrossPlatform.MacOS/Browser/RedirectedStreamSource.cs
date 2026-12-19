// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// How the mixer pulls a macOS redirected stream: the registered <see cref="IRedirectedSource"/>, stateless, which mixes
/// the <see cref="RedirectedStream"/> the mixer holds through its <see cref="MacMixerStream"/>.
/// </summary>
internal sealed class RedirectedStreamSource : IRedirectedSource
{
    /// <summary>
    /// Initializes a new instance of the <see cref="RedirectedStreamSource"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal RedirectedStreamSource()
    {
    }

    /// <inheritdoc />
    [AllocationFree]
    public void MixInto(Handle source, Span<float> left, Span<float> right, long hostNanoseconds, long cycle)
    {
        if (source is not MacMixerStream { Value: var stream })
        {
            throw new InvalidCastException("macOS mixes only its own redirected streams.");
        }

        stream.MixInto(left, right, cycle);
    }
}
