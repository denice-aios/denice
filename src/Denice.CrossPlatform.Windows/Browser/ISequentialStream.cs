// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>ISequentialStream, in vtable order.</summary>
[GeneratedComInterface]
[Guid("0c733a30-2a1c-11ce-ade5-00aa0044773d")]
internal partial interface ISequentialStream
{
    /// <summary>Read.</summary>
    /// <param name="data">The buffer.</param>
    /// <param name="bytes">The bytes asked for.</param>
    /// <param name="read">Receives the bytes read.</param>
    /// <returns>The HRESULT.</returns>
    [PreserveSig]
    int Read(nint data, uint bytes, nint read);

    /// <summary>Write.</summary>
    /// <param name="data">The bytes.</param>
    /// <param name="bytes">Their count.</param>
    /// <param name="written">Receives the bytes written.</param>
    /// <returns>The HRESULT.</returns>
    [PreserveSig]
    int Write(nint data, uint bytes, nint written);
}
