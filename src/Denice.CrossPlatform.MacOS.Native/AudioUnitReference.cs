// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// An audio unit as <see cref="IAudioToolbox.RedirectOutputUnits"/>'s replacements hand it to the
/// <see cref="IAudioUnitHookTarget"/>: equal for the same unit on every call, and written as its address in hexadecimal,
/// so the redirection's traces name the unit as before.
/// </summary>
/// <param name="Value">The <c>AudioUnit</c>.</param>
internal sealed record AudioUnitReference(nint Value) : Handle<nint>(Value)
{
    /// <inheritdoc />
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"0x{Value:x}");
}
