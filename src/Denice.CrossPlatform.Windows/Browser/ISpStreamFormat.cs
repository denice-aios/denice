// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>ISpStreamFormat (sapi.h), in vtable order.</summary>
[GeneratedComInterface]
[Guid("BED530BE-2606-4F4D-A1C0-54C5CDA5566F")]
internal partial interface ISpStreamFormat : IStream
{
    /// <summary>GetFormat.</summary>
    /// <param name="formatId">Receives the format GUID.</param>
    /// <param name="format">Receives a CoTaskMem WAVEFORMATEX.</param>
    /// <returns>The HRESULT.</returns>
    [PreserveSig]
    int GetFormat(out Guid formatId, out nint format);
}
