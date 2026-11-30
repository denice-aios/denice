// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Hardware.Recording;

/// <summary>
/// The Objective-C, Core Video and Core Foundation calls the H.264 video writer owns. This assembly declares its own
/// runtime imports for its own selectors; Denice.CrossPlatform.MacOS declares the ones its audio track uses.
/// </summary>
internal static partial class VideoNative
{
    /// <summary>The system AVFoundation framework binary.</summary>
    internal const string AvFoundation = "/System/Library/Frameworks/AVFoundation.framework/AVFoundation";

    /// <summary>The system Core Video framework binary.</summary>
    internal const string CoreVideo = "/System/Library/Frameworks/CoreVideo.framework/CoreVideo";

    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    /// <summary>Sends a selector, named as text, with no argument.</summary>
    /// <param name="receiver">The Objective-C receiver.</param>
    /// <param name="selector">The selector name.</param>
    /// <returns>The native result.</returns>
    internal static nint Send(nint receiver, string selector) => Message(receiver, Selector(selector));

    /// <summary>Sends a selector, named as text, with one pointer-sized argument.</summary>
    /// <param name="receiver">The Objective-C receiver.</param>
    /// <param name="selector">The selector name.</param>
    /// <param name="argument">The native argument.</param>
    /// <returns>The native result.</returns>
    internal static nint Send(nint receiver, string selector, nint argument) => MessageArgument(receiver, Selector(selector), argument);

    /// <summary>Sends a selector, named as text, to a retained receiver.</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector name.</param>
    /// <returns>The native result.</returns>
    internal static nint Send(RetainedHandle receiver, string selector) => Message(receiver, Selector(selector));

    /// <summary>Sends a selector, named as text, with one pointer-sized argument to a retained receiver.</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector name.</param>
    /// <param name="argument">The argument.</param>
    /// <returns>The native result.</returns>
    internal static nint Send(RetainedHandle receiver, string selector, nint argument) => MessageArgument(receiver, Selector(selector), argument);

    /// <summary>Creates an autoreleased NSString.</summary>
    /// <param name="text">The UTF-8 string.</param>
    /// <returns>The NSString.</returns>
    internal static nint String(string text) => StringMessage(GetClass("NSString"), Selector("stringWithUTF8String:"), text);

    /// <summary>Creates an autoreleased NSNumber.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The NSNumber.</returns>
    internal static nint Number(long value) => Send(GetClass("NSNumber"), "numberWithLongLong:", (nint)value);

    /// <summary>Reads an exported framework constant (an object pointer).</summary>
    /// <param name="library">The loaded framework handle.</param>
    /// <param name="symbol">The exported symbol.</param>
    /// <returns>The constant's value.</returns>
    internal static nint Constant(nint library, string symbol) => Marshal.ReadIntPtr(NativeLibrary.GetExport(library, symbol));

    /// <summary>Reads an NSString as managed text.</summary>
    /// <param name="value">The NSString, or zero.</param>
    /// <returns>The text, or <see langword="null"/>.</returns>
    internal static string? Text(nint value) => Marshal.PtrToStringUTF8(Send(value, "UTF8String"));

    /// <summary>Looks up an Objective-C class by name.</summary>
    /// <param name="name">The class name.</param>
    /// <returns>The class pointer.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_getClass", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nint GetClass(string name);

    /// <summary>Registers an Objective-C selector name.</summary>
    /// <param name="name">The selector name.</param>
    /// <returns>The selector.</returns>
    [LibraryImport(ObjC, EntryPoint = "sel_registerName", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nint Selector(string name);

    /// <summary>Sends a message with no argument.</summary>
    /// <param name="receiver">The Objective-C receiver.</param>
    /// <param name="selector">The registered Objective-C selector.</param>
    /// <returns>The native result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nint Message(nint receiver, nint selector);

    /// <summary>Sends a message with no argument to a retained receiver.</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <returns>The native result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nint Message(RetainedHandle receiver, nint selector);

    /// <summary>Sends a message with one pointer-sized argument.</summary>
    /// <param name="receiver">The Objective-C receiver.</param>
    /// <param name="selector">The registered Objective-C selector.</param>
    /// <param name="argument">The native argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nint MessageArgument(nint receiver, nint selector, nint argument);

    /// <summary>Sends a message with one pointer-sized argument to a retained receiver.</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="argument">The argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nint MessageArgument(RetainedHandle receiver, nint selector, nint argument);

    /// <summary>Sends a message whose one argument is a retained object.</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="argument">The argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nint MessageArgument(RetainedHandle receiver, nint selector, RetainedHandle argument);

    /// <summary>Sends a message with one UTF-8 string argument.</summary>
    /// <param name="receiver">The Objective-C receiver.</param>
    /// <param name="selector">The registered Objective-C selector.</param>
    /// <param name="text">The UTF-8 string.</param>
    /// <returns>The native result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nint StringMessage(nint receiver, nint selector, string text);

    /// <summary>Sends a message with two pointer-sized arguments.</summary>
    /// <param name="receiver">The Objective-C receiver.</param>
    /// <param name="selector">The registered Objective-C selector.</param>
    /// <param name="first">The first native argument.</param>
    /// <param name="second">The second native argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nint MessageTwo(nint receiver, nint selector, nint first, nint second);

    /// <summary>Sends a message whose first argument is a retained object.</summary>
    /// <param name="receiver">The Objective-C receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="first">The first.</param>
    /// <param name="second">The second.</param>
    /// <returns>The native result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nint MessageTwo(nint receiver, nint selector, RetainedHandle first, nint second);

    /// <summary>Sends <c>initWithURL:fileType:error:</c>.</summary>
    /// <param name="receiver">The Objective-C receiver.</param>
    /// <param name="selector">The registered Objective-C selector.</param>
    /// <param name="url">The destination file URL.</param>
    /// <param name="fileType">The exported MP4 file type.</param>
    /// <param name="error">The returned native error.</param>
    /// <returns>The writer, or zero.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nint InitializeWriter(nint receiver, nint selector, nint url, nint fileType, out nint error);

    /// <summary>Sends a message that returns a BOOL.</summary>
    /// <param name="receiver">The Objective-C receiver.</param>
    /// <param name="selector">The registered Objective-C selector.</param>
    /// <returns>The native boolean byte.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial byte BoolMessage(RetainedHandle receiver, nint selector);

    /// <summary>Sends a message with a retained object argument that returns a BOOL.</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="argument">The argument.</param>
    /// <returns>The native boolean byte.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial byte BoolArgument(RetainedHandle receiver, nint selector, nint argument);

    /// <summary>Sends a message with a retained object argument that returns a BOOL.</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="argument">The retained argument.</param>
    /// <returns>The native boolean byte.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial byte BoolArgument(RetainedHandle receiver, nint selector, RetainedHandle argument);

    /// <summary>Sends a message whose one argument is a media timestamp.</summary>
    /// <param name="receiver">The Objective-C receiver.</param>
    /// <param name="selector">The registered Objective-C selector.</param>
    /// <param name="time">The media timestamp.</param>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial void TimeMessage(RetainedHandle receiver, nint selector, PresentationTime time);

    /// <summary>Sends <c>appendPixelBuffer:withPresentationTime:</c>.</summary>
    /// <param name="receiver">The Objective-C receiver.</param>
    /// <param name="selector">The registered Objective-C selector.</param>
    /// <param name="buffer">The retained pixel buffer.</param>
    /// <param name="time">The media timestamp.</param>
    /// <returns>The native boolean byte.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial byte AppendPixelBuffer(RetainedHandle receiver, nint selector, RetainedHandle buffer, PresentationTime time);

    /// <summary>Allocates a reusable pixel buffer subject to a fixed allocation threshold.</summary>
    /// <param name="allocator">The default allocator.</param>
    /// <param name="pool">The writer's pixel buffer pool.</param>
    /// <param name="attributes">The retained allocation limit.</param>
    /// <param name="buffer">The owned output buffer.</param>
    /// <returns>The Core Video status.</returns>
    [LibraryImport(CoreVideo)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial int CVPixelBufferPoolCreatePixelBufferWithAuxAttributes(nint allocator, nint pool, RetainedHandle attributes, out nint buffer);

    /// <summary>Obtains the IOSurface backing a Metal-compatible pixel buffer.</summary>
    /// <param name="buffer">The pixel buffer.</param>
    /// <returns>The borrowed IOSurface.</returns>
    [LibraryImport(CoreVideo)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nint CVPixelBufferGetIOSurface(RetainedHandle buffer);

    /// <summary>Locks a pixel buffer's base address for CPU access.</summary>
    /// <param name="buffer">The pixel buffer.</param>
    /// <param name="flags">The native operation flags.</param>
    /// <returns>The Core Video status.</returns>
    [LibraryImport(CoreVideo)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial int CVPixelBufferLockBaseAddress(RetainedHandle buffer, nuint flags);

    /// <summary>Unlocks a pixel buffer's base address.</summary>
    /// <param name="buffer">The pixel buffer.</param>
    /// <param name="flags">The native operation flags.</param>
    /// <returns>The Core Video status.</returns>
    [LibraryImport(CoreVideo)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial int CVPixelBufferUnlockBaseAddress(RetainedHandle buffer, nuint flags);

    /// <summary>Reads a locked pixel buffer's base address.</summary>
    /// <param name="buffer">The pixel buffer.</param>
    /// <returns>The base address.</returns>
    [LibraryImport(CoreVideo)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nint CVPixelBufferGetBaseAddress(RetainedHandle buffer);

    /// <summary>Reads a pixel buffer's bytes per row.</summary>
    /// <param name="buffer">The pixel buffer.</param>
    /// <returns>The stride.</returns>
    [LibraryImport(CoreVideo)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nuint CVPixelBufferGetBytesPerRow(RetainedHandle buffer);

    /// <summary>Retains a Core Foundation object.</summary>
    /// <param name="value">The native object.</param>
    /// <returns>The retained object.</returns>
    [LibraryImport(CoreFoundation)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nint CFRetain(RetainedHandle value);

    /// <summary>Releases a Core Foundation object.</summary>
    /// <param name="value">The native object.</param>
    [LibraryImport(CoreFoundation)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial void CFRelease(nint value);

    /// <summary>Copies memory between non-overlapping or overlapping ranges.</summary>
    /// <param name="destination">The destination address.</param>
    /// <param name="source">The source address.</param>
    /// <param name="length">The byte length.</param>
    /// <returns>The destination.</returns>
    [LibraryImport("/usr/lib/libSystem.B.dylib", EntryPoint = "memmove")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    internal static partial nint CopyMemory(nint destination, nint source, nuint length);
}
