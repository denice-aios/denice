// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices.Marshalling;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The HRESULTs and classes of the browser-audio redirection and the mixer's output, and the final release of a COM
/// wrapper it is handed; the COM shapes that go through the COM runtime owner are the registered <see cref="IComShapes"/>'s.
/// </summary>
internal static class ComNative
{
    /// <summary>S_OK.</summary>
    internal const int Ok = 0;

    /// <summary>E_NOINTERFACE.</summary>
    internal const int NoInterface = unchecked((int)0x80004002);

    /// <summary>E_NOTIMPL.</summary>
    internal const int NotImplemented = unchecked((int)0x80004001);

    /// <summary>E_POINTER.</summary>
    internal const int InvalidPointer = unchecked((int)0x80004003);

    /// <summary>E_FAIL.</summary>
    internal const int Failed = unchecked((int)0x80004005);

    /// <summary>HRESULT_FROM_WIN32(ERROR_NOT_FOUND), what GetDefaultAudioEndpoint returns with no endpoint.</summary>
    internal const int NotFound = unchecked((int)0x80070490);

    /// <summary>CLSCTX_ALL.</summary>
    internal const uint AllContexts = 0x17;

    /// <summary>CLSID_MMDeviceEnumerator.</summary>
    internal static readonly Guid DeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");

    /// <summary>CLSID_SpVoice.</summary>
    internal static readonly Guid SpVoice = new("96749377-3391-11D2-9EE3-00C04F797396");

    /// <summary>Releases a COM wrapper's own reference now rather than at its finalization; anything else is ignored.</summary>
    /// <param name="wrapper">The wrapper, or <see langword="null"/>.</param>
    internal static void FinalRelease(object? wrapper)
    {
        if (wrapper is ComObject com)
        {
            com.FinalRelease();
        }
    }
}
