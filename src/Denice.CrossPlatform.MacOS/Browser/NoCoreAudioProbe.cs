// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// The macOS browser audio's probe in a normal run: it observes nothing, so every probe call site does
/// nothing. A proof test registers the Denice.CrossPlatform.MacOS.Proof probe in its place.
/// </summary>
internal sealed class NoCoreAudioProbe : ICoreAudioProbe
{
    /// <summary>
    /// Initializes a new instance of the <see cref="NoCoreAudioProbe"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal NoCoreAudioProbe()
    {
    }

    /// <inheritdoc />
    public void Note(string text)
    {
    }

    /// <inheritdoc />
    public void Count(string name, long amount)
    {
    }

    /// <inheritdoc />
    public void RecordCall(Handle stream, string name, string? detail)
    {
    }

    /// <inheritdoc />
    public void OwnHandle(Handle stream)
    {
    }

    /// <inheritdoc />
    public void OnCycle(long hostNanoseconds, int frames, IMixerRender render)
    {
    }

    /// <inheritdoc />
    [AllocationFree]
    public void OnPull(RedirectedStream stream, long cycle, ReadOnlySpan<float> first, ReadOnlySpan<float> second)
    {
    }

    /// <inheritdoc />
    public void OnControl(string what, Handle unit, RedirectedStream? stream, IMixer? mixer)
    {
    }

    /// <inheritdoc />
    public void Report(IMixer core)
    {
    }
}
