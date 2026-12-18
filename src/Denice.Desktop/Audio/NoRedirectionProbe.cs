// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Desktop.Audio;

/// <summary>The probe of a normal run: off, so every <see cref="IAudioTrace"/> call returns at once and formats nothing.</summary>
internal sealed class NoRedirectionProbe : IRedirectionProbe
{
    /// <summary>
    /// Initializes a new instance of the <see cref="NoRedirectionProbe"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal NoRedirectionProbe()
    {
    }

    /// <inheritdoc />
    public bool IsOn => false;

    /// <inheritdoc />
    public void Note(string text)
    {
        // Nothing observes a normal run.
    }

    /// <inheritdoc />
    public void Count(string name, long amount)
    {
        // Nothing observes a normal run.
    }

    /// <inheritdoc />
    public void RecordCall(Handle stream, string name, string? detail)
    {
        // Nothing observes a normal run.
    }

    /// <inheritdoc />
    public void OwnHandle(Handle stream)
    {
        // Nothing observes a normal run.
    }
}
