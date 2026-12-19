// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>A failed COM step: which call failed and its HRESULT. The caller decides what exception it becomes.</summary>
/// <param name="Operation">The call, such as <c>IAudioClient::Initialize</c>.</param>
/// <param name="Status">The HRESULT.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct ComFailure(string Operation, int Status)
{
    /// <summary>Describes the failure as "<c>Operation failed with 0x…</c>".</summary>
    /// <returns>The description.</returns>
    public string Describe() => string.Create(CultureInfo.InvariantCulture, $"{Operation} failed with 0x{Status:x8}.");
}
