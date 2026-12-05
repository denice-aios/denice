// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// How the mixer pulls a macOS redirected stream: the registered <see cref="IRedirectedSource"/>, stateless, which mixes
/// the <see cref="RedirectedStream"/> the mixer holds.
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
    public void MixInto(MixerSource source, Span<float> left, Span<float> right, long hostNanoseconds, long cycle) =>
        ((RedirectedStream)source).MixInto(left, right, cycle);
}
