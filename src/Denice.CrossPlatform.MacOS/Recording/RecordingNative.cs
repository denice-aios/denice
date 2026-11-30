// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Recording;

/// <summary>Typed Objective-C, Core Foundation and Core Media calls used by the recording's audio track and the host clock.</summary>
internal static partial class RecordingNative
{
    /// <summary>The system AVFoundation framework binary.</summary>
    internal const string AvFoundation = "/System/Library/Frameworks/AVFoundation.framework/AVFoundation";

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

    /// <summary>Invokes Send with the declared native ABI.</summary>
    /// <param name="receiver">The Objective-C receiver.</param>
    /// <param name="selector">The registered Objective-C selector.</param>
    /// <param name="argument">The native argument.</param>
    /// <returns>The native result.</returns>
    internal static nint Send(nint receiver, string selector, nint argument) => MessageArgument(receiver, Selector(selector), argument);

    /// <summary>Sends a selector while retaining its media handles.</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <returns>The native result.</returns>
    internal static nint Send(MediaHandle receiver, string selector) => Message(receiver, Selector(selector));

    /// <summary>Sends a selector while retaining its media handles.</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="argument">The argument.</param>
    /// <returns>The native result.</returns>
    internal static nint Send(MediaHandle receiver, string selector, nint argument) => MessageArgument(receiver, Selector(selector), argument);

    /// <summary>Invokes Number with the declared native ABI.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The native result.</returns>
    internal static nint Number(long value) => Send(GetClass("NSNumber"), "numberWithLongLong:", (nint)value);

    /// <summary>Invokes Constant with the declared native ABI.</summary>
    /// <param name="library">The loaded framework handle.</param>
    /// <param name="symbol">The symbol.</param>
    /// <returns>The native result.</returns>
    internal static nint Constant(nint library, string symbol) => Marshal.ReadIntPtr(NativeLibrary.GetExport(library, symbol));

    /// <summary>Invokes GetClass with the declared native ABI.</summary>
    /// <param name="name">The runtime name.</param>
    /// <returns>The native result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_getClass", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nint GetClass(string name);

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

    /// <summary>Invokes Objective-C while retaining the owning media handles.</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <returns>The native result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nint Message(MediaHandle receiver, nint selector);

    /// <summary>Invokes MessageArgument with the declared native ABI.</summary>
    /// <param name="receiver">The Objective-C receiver.</param>
    /// <param name="selector">The registered Objective-C selector.</param>
    /// <param name="argument">The native argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nint MessageArgument(nint receiver, nint selector, nint argument);

    /// <summary>Invokes Objective-C while retaining the owning media handles.</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="argument">The argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nint MessageArgument(MediaHandle receiver, nint selector, nint argument);

    /// <summary>Invokes MessageTwo with the declared native ABI.</summary>
    /// <param name="receiver">The Objective-C receiver.</param>
    /// <param name="selector">The registered Objective-C selector.</param>
    /// <param name="first">The first native argument.</param>
    /// <param name="second">The second native argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nint MessageTwo(nint receiver, nint selector, nint first, nint second);

    /// <summary>Invokes BoolMessage with the declared native ABI.</summary>
    /// <param name="receiver">The Objective-C receiver.</param>
    /// <param name="selector">The registered Objective-C selector.</param>
    /// <returns>The native result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial byte BoolMessage(MediaHandle receiver, nint selector);

    /// <summary>Invokes BoolArgument with the declared native ABI.</summary>
    /// <param name="receiver">The Objective-C receiver.</param>
    /// <param name="selector">The registered Objective-C selector.</param>
    /// <param name="argument">The native argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial byte BoolArgument(MediaHandle receiver, nint selector, nint argument);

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
