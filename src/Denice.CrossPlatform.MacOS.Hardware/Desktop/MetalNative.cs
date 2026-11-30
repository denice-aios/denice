// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Hardware.Desktop;

/// <summary>
/// The Objective-C message signatures and the Metal entry point the GPU window owns. This assembly declares its own
/// runtime imports for its own selectors (Denice.CrossPlatform.MacOS declares the ones its Cocoa event loop and audio use).
/// </summary>
internal static partial class MetalNative
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    // x86_64 returns a 32-byte CGRect through hidden memory and requires objc_msgSend_stret; arm64 has no
    // objc_msgSend_stret and returns CGRect, a homogeneous aggregate of four doubles, in registers through objc_msgSend.
    // The runtime exports objc_msgSend_stret exactly where the indirect convention applies.
    private static readonly bool RectReturnedIndirectly = NativeLibrary.TryGetExport(NativeLibrary.Load(ObjC), "objc_msgSend_stret", out _);

    /// <summary>Looks up an Objective-C class by name.</summary>
    /// <param name="name">The class name.</param>
    /// <returns>The class pointer.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_getClass", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint GetClass(string name);

    /// <summary>Registers an Objective-C selector name.</summary>
    /// <param name="name">The selector name.</param>
    /// <returns>The selector.</returns>
    [LibraryImport(ObjC, EntryPoint = "sel_registerName", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint Selector(string name);

    /// <summary>Sends a message with no argument.</summary>
    /// <param name="obj">The native receiver.</param>
    /// <param name="sel">The registered Objective-C selector.</param>
    /// <returns>The native result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    internal static partial nint Send(nint obj, nint sel);

    /// <summary>Sends a message with one pointer-sized argument.</summary>
    /// <param name="obj">The native receiver.</param>
    /// <param name="sel">The registered Objective-C selector.</param>
    /// <param name="arg">The native message argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    internal static partial nint Send(nint obj, nint sel, nint arg);

    /// <summary>Sends a message with three pointer-sized arguments.</summary>
    /// <param name="obj">The native receiver.</param>
    /// <param name="sel">The registered Objective-C selector.</param>
    /// <param name="a">The first native argument.</param>
    /// <param name="b">The second native argument.</param>
    /// <param name="c">The third native argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    internal static partial nint Send(nint obj, nint sel, nint a, nint b, nint c);

    /// <summary>Sends a message with no argument to an owned receiver.</summary>
    /// <param name="obj">The owned receiver.</param>
    /// <param name="sel">The registered Objective-C selector.</param>
    /// <returns>The native result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    internal static partial nint Send(MetalObject obj, nint sel);

    /// <summary>Sends a message with one pointer-sized argument to an owned receiver.</summary>
    /// <param name="obj">The owned receiver.</param>
    /// <param name="sel">The registered Objective-C selector.</param>
    /// <param name="arg">The native message argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    internal static partial nint Send(MetalObject obj, nint sel, nint arg);

    /// <summary>Sends a message with three pointer-sized arguments to an owned receiver.</summary>
    /// <param name="obj">The owned receiver.</param>
    /// <param name="sel">The registered Objective-C selector.</param>
    /// <param name="a">The first native argument.</param>
    /// <param name="b">The second native argument.</param>
    /// <param name="c">The third native argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    internal static partial nint Send(MetalObject obj, nint sel, nint a, nint b, nint c);

    /// <summary>Sends a message whose one argument is a size to an owned receiver.</summary>
    /// <param name="obj">The owned receiver.</param>
    /// <param name="sel">The registered Objective-C selector.</param>
    /// <param name="size">The drawable dimensions.</param>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    internal static partial void SetSize(MetalObject obj, nint sel, Size size);

    /// <summary>Reads an Objective-C floating-point property of an owned receiver.</summary>
    /// <param name="obj">The owned receiver.</param>
    /// <param name="sel">The registered property selector.</param>
    /// <returns>The property value.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    internal static partial double GetDouble(MetalObject obj, nint sel);

    /// <summary>Sends <c>initWithContentRect:styleMask:backing:defer:</c>.</summary>
    /// <param name="obj">The native receiver.</param>
    /// <param name="sel">The registered Objective-C selector.</param>
    /// <param name="rect">The native rectangle.</param>
    /// <param name="style">The Cocoa window style mask.</param>
    /// <param name="backing">The Cocoa backing store type.</param>
    /// <param name="defer">Whether window creation is deferred.</param>
    /// <returns>The window.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    internal static partial nint Window(nint obj, nint sel, Rect rect, nuint style, nuint backing, byte defer);

    /// <summary>Sends <c>texture2DDescriptorWithPixelFormat:width:height:mipmapped:</c>.</summary>
    /// <param name="obj">The native receiver.</param>
    /// <param name="sel">The registered Objective-C selector.</param>
    /// <param name="format">The native texture pixel format.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <param name="mipmapped">Whether to allocate mipmap levels.</param>
    /// <returns>The texture descriptor.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    internal static partial nint TextureDescriptor(nint obj, nint sel, nuint format, nuint width, nuint height, byte mipmapped);

    /// <summary>Reads an Objective-C property that returns a point.</summary>
    /// <param name="obj">The native receiver.</param>
    /// <param name="sel">The registered Objective-C selector.</param>
    /// <returns>The point.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    internal static partial Point GetPoint(nint obj, nint sel);

    /// <summary>Reads an Objective-C BOOL without interpreting unused return-register bits.</summary>
    /// <param name="obj">The native receiver.</param>
    /// <param name="sel">The registered property selector.</param>
    /// <returns>The native boolean byte.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    internal static partial byte GetBool(nint obj, nint sel);

    /// <summary>Reads an Objective-C BOOL of an owned receiver without interpreting unused return-register bits.</summary>
    /// <param name="obj">The owned receiver.</param>
    /// <param name="sel">The registered property selector.</param>
    /// <returns>The native boolean byte.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    internal static partial byte GetBool(MetalObject obj, nint sel);

    /// <summary>Creates an NSString from UTF-8 text.</summary>
    /// <param name="obj">The NSString class.</param>
    /// <param name="sel">The registered Objective-C selector.</param>
    /// <param name="utf8">The UTF-8 string.</param>
    /// <returns>The autoreleased string.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint String(nint obj, nint sel, string utf8);

    /// <summary>Creates the system default Metal device.</summary>
    /// <returns>The retained device, or zero when the Mac has no Metal GPU.</returns>
    [LibraryImport("/System/Library/Frameworks/Metal.framework/Metal")]
    internal static partial nint MTLCreateSystemDefaultDevice();

    /// <summary>Reads an Objective-C property that returns a rectangle, using the struct-return convention of the running architecture.</summary>
    /// <param name="rect">The native rectangle.</param>
    /// <param name="obj">The native receiver.</param>
    /// <param name="sel">The registered Objective-C selector.</param>
    internal static void GetRect(out Rect rect, nint obj, nint sel)
    {
        if (RectReturnedIndirectly)
        {
            GetRectIndirect(out rect, obj, sel);
        }
        else
        {
            rect = GetRectDirect(obj, sel);
        }
    }

    /// <summary>Sends a selector, named as text, with no argument.</summary>
    /// <param name="obj">The native receiver.</param>
    /// <param name="selector">The Objective-C selector name.</param>
    /// <returns>The native result.</returns>
    internal static nint Call(nint obj, string selector) => Send(obj, Selector(selector));

    /// <summary>Sends a selector, named as text, with one pointer-sized argument.</summary>
    /// <param name="obj">The native receiver.</param>
    /// <param name="selector">The Objective-C selector name.</param>
    /// <param name="arg">The native message argument.</param>
    /// <returns>The native result.</returns>
    internal static nint Call(nint obj, string selector, nint arg) => Send(obj, Selector(selector), arg);

    /// <summary>Sends a selector, named as text, with no argument to an owned receiver.</summary>
    /// <param name="obj">The owned receiver.</param>
    /// <param name="selector">The Objective-C selector name.</param>
    /// <returns>The native result.</returns>
    internal static nint Call(MetalObject obj, string selector) => Send(obj, Selector(selector));

    /// <summary>Sends a selector, named as text, with one pointer-sized argument to an owned receiver.</summary>
    /// <param name="obj">The owned receiver.</param>
    /// <param name="selector">The Objective-C selector name.</param>
    /// <param name="arg">The native message argument.</param>
    /// <returns>The native result.</returns>
    internal static nint Call(MetalObject obj, string selector, nint arg) => Send(obj, Selector(selector), arg);

    /// <summary>Creates an autoreleased NSString.</summary>
    /// <param name="value">The managed text.</param>
    /// <returns>The NSString.</returns>
    internal static nint Text(string value) => String(GetClass("NSString"), Selector("stringWithUTF8String:"), value);

    /// <summary>Releases a retained Objective-C object; zero is ignored.</summary>
    /// <param name="obj">The native object.</param>
    internal static void Release(nint obj)
    {
        if (obj != 0)
        {
            Call(obj, "release");
        }
    }

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend_stret")]
    private static partial void GetRectIndirect(out Rect rect, nint obj, nint sel);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial Rect GetRectDirect(nint obj, nint sel);

    /// <summary>Native Cocoa point layout.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Point(double X, double Y);

    /// <summary>Native Cocoa size layout.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Size(double Width, double Height);

    /// <summary>Native Cocoa rectangle layout.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Rect(Point Origin, Size Size);
}
