// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>IMMEndpoint, in vtable order.</summary>
[GeneratedComInterface]
[Guid("1BE09788-6894-4089-8586-9A2A6C265AC5")]
internal partial interface IMMEndpoint
{
    /// <summary>GetDataFlow.</summary>
    /// <param name="flow">Receives the EDataFlow.</param>
    /// <returns>The HRESULT.</returns>
    [PreserveSig]
    int GetDataFlow(out int flow);
}
