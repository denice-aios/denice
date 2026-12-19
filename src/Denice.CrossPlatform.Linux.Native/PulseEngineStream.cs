// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// A browser engine's <c>pa_stream</c> as the redirection hands it to the <see cref="IPulseRedirectionTarget"/>: one per
/// stream for its whole life, equal for the same stream, and written as its address in hexadecimal, so the redirection's
/// traces name the stream as before.
/// </summary>
/// <param name="Value">The <c>pa_stream*</c>.</param>
internal sealed record PulseEngineStream(nint Value) : Handle<nint>(Value)
{
    /// <inheritdoc />
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"0x{Value:x}");
}
