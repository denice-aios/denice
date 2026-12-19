// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop.Audio;

/// <summary>
/// The <see cref="IAudioTrace"/>: each report goes to the registered <see cref="IRedirectionProbe"/>, fetched from the lookup
/// at each call. Normal runs register <see cref="NoRedirectionProbe"/>, so every call returns at once. Made only in the
/// assembly's Register method and handed out only as its interface.
/// </summary>
public sealed class AudioTrace : IAudioTrace
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AudioTrace"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal AudioTrace()
    {
    }

    /// <inheritdoc />
    public bool IsOn => ServiceLookup.Get<IRedirectionProbe>().IsOn;

    /// <inheritdoc />
    public void Note(string text) => ServiceLookup.Get<IRedirectionProbe>().Note(text);

    /// <inheritdoc />
    public void Note(ref TraceText text)
    {
        if (text.Text() is { } formatted)
        {
            Note(formatted);
        }
    }

    /// <inheritdoc />
    public void Count(string name, long amount = 1) => ServiceLookup.Get<IRedirectionProbe>().Count(name, amount);

    /// <inheritdoc />
    public void Count(ref TraceText name, long amount = 1)
    {
        if (name.Text() is { } formatted)
        {
            Count(formatted, amount);
        }
    }

    /// <inheritdoc />
    public void RecordCall(Handle stream, string name, string? detail = null) => ServiceLookup.Get<IRedirectionProbe>().RecordCall(stream, name, detail);

    /// <inheritdoc />
    public void RecordCall(Handle stream, string name, ref TraceText detail)
    {
        if (detail.Text() is { } formatted)
        {
            RecordCall(stream, name, formatted);
        }
    }

    /// <inheritdoc />
    public void OwnHandle(Handle stream) => ServiceLookup.Get<IRedirectionProbe>().OwnHandle(stream);
}
