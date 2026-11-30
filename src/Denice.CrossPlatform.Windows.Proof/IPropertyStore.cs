// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Denice.CrossPlatform.Windows.Proof;

/// <summary>IPropertyStore, in vtable order.</summary>
[GeneratedComInterface]
[Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99")]
internal partial interface IPropertyStore
{
    /// <summary>GetCount.</summary>
    /// <param name="count">Receives the count.</param>
    /// <returns>The HRESULT.</returns>
    [PreserveSig]
    int GetCount(out uint count);

    /// <summary>GetAt.</summary>
    /// <param name="index">The index.</param>
    /// <param name="key">Receives the PROPERTYKEY.</param>
    /// <returns>The HRESULT.</returns>
    [PreserveSig]
    int GetAt(uint index, nint key);

    /// <summary>GetValue.</summary>
    /// <param name="key">The PROPERTYKEY.</param>
    /// <param name="value">Receives the PROPVARIANT.</param>
    /// <returns>The HRESULT.</returns>
    [PreserveSig]
    int GetValue(nint key, nint value);

    /// <summary>SetValue.</summary>
    /// <param name="key">The PROPERTYKEY.</param>
    /// <param name="value">The PROPVARIANT.</param>
    /// <returns>The HRESULT.</returns>
    [PreserveSig]
    int SetValue(nint key, nint value);

    /// <summary>Commit.</summary>
    /// <returns>The HRESULT.</returns>
    [PreserveSig]
    int Commit();
}
