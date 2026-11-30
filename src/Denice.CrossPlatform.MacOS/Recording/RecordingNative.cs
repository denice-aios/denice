// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Recording;

/// <summary>The Objective-C release, Core Foundation and Core Media host-clock calls the audio side uses.</summary>
internal static partial class RecordingNative
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    /// <summary>Reads the same mach-absolute-time clock used by Chromium audio capture.</summary>
    /// <returns>Host time in nanoseconds.</returns>
    internal static long HostNanoseconds()
    {
        MediaTime time = CMClockGetTime(CMClockGetHostTimeClock());
        return checked((long)((Int128)time.Value * 1_000_000_000 / time.Timescale));
    }

    /// <summary>Invokes Send with the declared native ABI.</summary>
    /// <param name="receiver">The Objective-C receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <returns>The native result.</returns>
    internal static nint Send(nint receiver, string selector) => Message(receiver, Selector(selector));

    /// <summary>Invokes Selector with the declared native ABI.</summary>
    /// <param name="name">The runtime name.</param>
    /// <returns>The native result.</returns>
    [LibraryImport(ObjC, EntryPoint = "sel_registerName", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nint Selector(string name);

    /// <summary>Invokes Message with the declared native ABI.</summary>
    /// <param name="receiver">The Objective-C receiver.</param>
    /// <param name="selector">The registered Objective-C selector.</param>
    /// <returns>The native result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nint Message(nint receiver, nint selector);

    /// <summary>Invokes CFRelease with the declared native ABI.</summary>
    /// <param name="value">The native value.</param>
    [LibraryImport(CoreFoundation)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial void CFRelease(nint value);

    [LibraryImport("/System/Library/Frameworks/CoreMedia.framework/CoreMedia")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CMClockGetHostTimeClock();

    [LibraryImport("/System/Library/Frameworks/CoreMedia.framework/CoreMedia")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial MediaTime CMClockGetTime(nint clock);
}
