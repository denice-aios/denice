// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.CompilerServices;
using Denice.Composition;

namespace Denice.Desktop.Audio;

/// <summary>
/// An interpolated <see cref="IAudioTrace"/> message: formatted, with the invariant culture, only while the registered probe is on,
/// so a normal build never formats a trace message or evaluates its holes' formatting.
/// </summary>
[InterpolatedStringHandler]
public ref struct TraceText
{
    private readonly bool _on;
    private DefaultInterpolatedStringHandler _text;

    /// <summary>Initializes a new instance of the <see cref="TraceText"/> struct.</summary>
    /// <param name="literalLength">The literal characters in the message.</param>
    /// <param name="formattedCount">The holes in the message.</param>
    /// <param name="on">Whether the probe is on, and so whether the message is formatted.</param>
    public TraceText(int literalLength, int formattedCount, out bool on)
    {
        _on = on = ServiceLookup.Get<IAudioTrace>().IsOn;
        _text = on ? new DefaultInterpolatedStringHandler(literalLength, formattedCount, CultureInfo.InvariantCulture) : default;
    }

    /// <summary>Appends a literal part.</summary>
    /// <param name="value">The literal.</param>
    public void AppendLiteral(string value) => _text.AppendLiteral(value);

    /// <summary>Appends a hole.</summary>
    /// <typeparam name="T">The hole's type.</typeparam>
    /// <param name="value">The hole.</param>
    public void AppendFormatted<T>(T value) => _text.AppendFormatted(value);

    /// <summary>Appends a hole with a format.</summary>
    /// <typeparam name="T">The hole's type.</typeparam>
    /// <param name="value">The hole.</param>
    /// <param name="format">The format.</param>
    public void AppendFormatted<T>(T value, string? format) => _text.AppendFormatted(value, format);

    /// <summary>Gets the formatted message.</summary>
    /// <returns>The message, or null when the probe was off.</returns>
    internal string? Text() => _on ? _text.ToStringAndClear() : null;
}
