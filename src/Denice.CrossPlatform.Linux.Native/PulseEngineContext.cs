// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// A browser engine's <c>pa_context</c> as the redirection hands it to the <see cref="IPulseRedirectionTarget"/>: equal for
/// the same context, and written as its address in hexadecimal, so the redirection's traces name it as before.
/// </summary>
/// <param name="Value">The <c>pa_context*</c>.</param>
internal sealed record PulseEngineContext(nint Value) : Handle<nint>(Value)
{
    /// <inheritdoc />
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"0x{Value:x}");
}
