// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Windows.Native;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// The HRESULTs and COM shapes of the Windows browser-audio redirection and output, over the COM runtime owner: every COM
/// call, wrapper and borrowed pointer is <see cref="IComRuntime"/>'s (Denice.CrossPlatform.Windows.Native), fetched from the
/// lookup at each call, so this class holds no pointer and no service.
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

    /// <summary>Copies a string into CoTaskMem, zero-terminated, as GetId returns it.</summary>
    /// <param name="text">The string.</param>
    /// <returns>The CoTaskMem copy.</returns>
    internal static nint TaskString(string text) => ServiceLookup.Get<IComRuntime>().CopyToTaskMemory(System.Runtime.InteropServices.MemoryMarshal.AsBytes((text + '\0').AsSpan()));

    /// <summary>Writes a WAVEFORMATEXTENSIBLE into CoTaskMem.</summary>
    /// <param name="rate">The rate.</param>
    /// <param name="channels">The channels.</param>
    /// <param name="bits">The bits per sample.</param>
    /// <param name="floating">Whether the samples are IEEE float.</param>
    /// <returns>The CoTaskMem format.</returns>
    internal static nint TaskFormat(int rate, int channels, int bits, bool floating)
    {
        Span<byte> format = stackalloc byte[WaveFormat.ExtensibleSize];
        WaveFormat.WriteExtensible(format, rate, channels, bits, floating);
        return ServiceLookup.Get<IComRuntime>().CopyToTaskMemory(format);
    }

    /// <summary>Reads the WAVEFORMATEX a native caller lends for one call.</summary>
    /// <param name="format">The format; never zero.</param>
    /// <returns>The format.</returns>
    internal static WaveFormat ReadFormat(nint format)
    {
        IComRuntime com = ServiceLookup.Get<IComRuntime>();
        return WaveFormat.Read(com.Borrow<byte>(format, WaveFormat.SizeOf(com.Borrow<ushort>(format, 1)[0])));
    }

    /// <summary>Wraps a real COM object and releases the caller's reference to it, leaving the wrapper's own.</summary>
    /// <typeparam name="T">The generated COM interface.</typeparam>
    /// <param name="pointer">The object.</param>
    /// <returns>The wrapper.</returns>
    internal static T Take<T>(nint pointer)
        where T : class
    {
        IComRuntime com = ServiceLookup.Get<IComRuntime>();
        T wrapped = com.Wrap<T>(pointer);
        _ = com.Release(pointer);
        return wrapped;
    }

    /// <summary>Gets the QPC time in 100 ns units from the lookup's clock (on Windows its timestamps are QPC ticks).</summary>
    /// <returns>The time.</returns>
    internal static ulong Counter100ns()
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        return (ulong)(clock.GetTimestamp() * (10_000_000.0 / clock.TimestampFrequency));
    }
}
