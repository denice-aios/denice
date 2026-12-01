// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>IAudioClock, in vtable order.</summary>
[GeneratedComInterface]
[Guid("CD63314F-3FBA-4a1b-812C-EF96358728E7")]
internal partial interface IAudioClock
{
    /// <summary>GetFrequency.</summary>
    /// <param name="frequency">Receives positions per second.</param>
    /// <returns>The HRESULT.</returns>
    [PreserveSig]
    int GetFrequency(out ulong frequency);

    /// <summary>GetPosition.</summary>
    /// <param name="position">Receives the position.</param>
    /// <param name="counter">Receives the QPC time in 100 ns units.</param>
    /// <returns>The HRESULT.</returns>
    [PreserveSig]
    int GetPosition(out ulong position, nint counter);

    /// <summary>GetCharacteristics.</summary>
    /// <param name="characteristics">Receives zero.</param>
    /// <returns>The HRESULT.</returns>
    [PreserveSig]
    int GetCharacteristics(out uint characteristics);
}
