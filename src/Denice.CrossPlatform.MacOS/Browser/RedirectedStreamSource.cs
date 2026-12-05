// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// One redirected stream as the mixer pulls it: the <see cref="IRedirectedSource"/> the mixer registers, over the
/// stream's plain state. Made by the registered <see cref="RedirectedSourceMaker"/> when the stream first joins the mixer.
/// </summary>
internal sealed class RedirectedStreamSource : IRedirectedSource
{
    private readonly RedirectedStream _stream;

    /// <summary>
    /// Initializes a new instance of the <see cref="RedirectedStreamSource"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    /// <param name="stream">The stream's state.</param>
    internal RedirectedStreamSource(RedirectedStream stream) => _stream = stream;

    /// <inheritdoc />
    public void MixInto(Span<float> left, Span<float> right, long hostNanoseconds, long cycle) => _stream.MixInto(left, right, cycle);
}
