// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// A wave-out handle as the redirection hands it to the <see cref="IWaveOutTarget"/>: made for one <c>waveOutOpen</c> and
/// kept until <c>waveOutClose</c>, equal for the same handle, and written as the number Chromium holds.
/// </summary>
/// <param name="Value">The handle number DENICE gave Chromium.</param>
internal sealed record WaveOutStream(nint Value) : Handle<nint>(Value)
{
    /// <inheritdoc />
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"0x{Value:x}");
}
