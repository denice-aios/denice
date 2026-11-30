// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Desktop;

/// <summary>Objective-C message signatures used by the Cocoa application and its event loop (the GPU window's own live in Denice.CrossPlatform.MacOS.Hardware).</summary>
internal static partial class MacNative
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    /// <summary>Writes a fixed diagnostic line in builds with DeniceAudioDiagnostics.</summary>
    /// <param name="message">A fixed NSString message without format substitutions.</param>
    [LibraryImport("/System/Library/Frameworks/Foundation.framework/Foundation", EntryPoint = "NSLog")]
    internal static partial void LogProof(nint message);

    /// <summary>Calls the native Cocoa or Metal operation with its ABI-compatible signature.</summary>
    /// <param name="name">The native runtime name.</param>
    /// <returns>The created object or native operation result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_getProtocol", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint GetProtocol(string name);

    /// <summary>Calls the native Cocoa or Metal operation with its ABI-compatible signature.</summary>
    /// <param name="cls">The Objective-C class pointer.</param>
    /// <param name="protocol">The registered protocol pointer.</param>
    /// <returns>The created object or native operation result.</returns>
    [LibraryImport(ObjC, EntryPoint = "class_addProtocol")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static partial bool AddProtocol(nint cls, nint protocol);

    /// <summary>Calls the native Cocoa or Metal operation with its ABI-compatible signature.</summary>
    /// <param name="name">The native runtime name.</param>
    /// <returns>The created object or native operation result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_getClass", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint GetClass(string name);

    /// <summary>Calls the native Cocoa or Metal operation with its ABI-compatible signature.</summary>
    /// <param name="name">The native runtime name.</param>
    /// <returns>The created object or native operation result.</returns>
    [LibraryImport(ObjC, EntryPoint = "sel_registerName", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint Selector(string name);

    /// <summary>Calls the native Cocoa or Metal operation with its ABI-compatible signature.</summary>
    /// <param name="parent">The superclass pointer.</param>
    /// <param name="name">The native runtime name.</param>
    /// <param name="extra">The additional class storage bytes.</param>
    /// <returns>The created object or native operation result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_allocateClassPair", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint AllocateClass(nint parent, string name, nuint extra);

    /// <summary>Calls the native Cocoa or Metal operation with its ABI-compatible signature.</summary>
    /// <param name="cls">The Objective-C class pointer.</param>
    [LibraryImport(ObjC, EntryPoint = "objc_registerClassPair")]
    internal static partial void RegisterClass(nint cls);

    /// <summary>Calls the native Cocoa or Metal operation with its ABI-compatible signature.</summary>
    /// <param name="cls">The Objective-C class pointer.</param>
    /// <param name="selector">The Objective-C selector name.</param>
    /// <param name="implementation">The unmanaged callback pointer.</param>
    /// <param name="types">The Objective-C method encoding.</param>
    /// <returns>The created object or native operation result.</returns>
    [LibraryImport(ObjC, EntryPoint = "class_addMethod", StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static partial bool AddMethod(nint cls, nint selector, nint implementation, string types);

    /// <summary>Calls the native Cocoa or Metal operation with its ABI-compatible signature.</summary>
    /// <param name="obj">The native receiver.</param>
    /// <param name="sel">The registered Objective-C selector.</param>
    /// <returns>The created object or native operation result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    internal static partial nint Send(nint obj, nint sel);

    /// <summary>Calls the native Cocoa or Metal operation with its ABI-compatible signature.</summary>
    /// <param name="obj">The native receiver.</param>
    /// <param name="sel">The registered Objective-C selector.</param>
    /// <param name="arg">The native message argument.</param>
    /// <returns>The created object or native operation result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    internal static partial nint Send(nint obj, nint sel, nint arg);

    /// <summary>Calls the native Cocoa or Metal operation with its ABI-compatible signature.</summary>
    /// <param name="obj">The native receiver.</param>
    /// <param name="sel">The registered Objective-C selector.</param>
    /// <param name="mask">The Cocoa event mask.</param>
    /// <param name="date">The event wait deadline.</param>
    /// <param name="mode">The Cocoa run-loop mode.</param>
    /// <param name="dequeue">Whether to dequeue the event.</param>
    /// <returns>The created object or native operation result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    internal static partial nint NextEvent(nint obj, nint sel, nuint mask, nint date, nint mode, byte dequeue);

    /// <summary>Calls the native Cocoa or Metal operation with its ABI-compatible signature.</summary>
    /// <param name="super">The Objective-C superclass dispatch record.</param>
    /// <param name="sel">The registered Objective-C selector.</param>
    /// <param name="arg">The native message argument.</param>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSendSuper")]
    internal static partial void SendSuper(ref Super super, nint sel, nint arg);

    /// <summary>Calls the native Cocoa or Metal operation with its ABI-compatible signature.</summary>
    /// <param name="obj">The native receiver.</param>
    /// <param name="sel">The registered Objective-C selector.</param>
    /// <param name="utf8">The UTF-8 string.</param>
    /// <returns>The created object or native operation result.</returns>
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint String(nint obj, nint sel, string utf8);

    /// <summary>Calls the native Cocoa or Metal operation with its ABI-compatible signature.</summary>
    /// <param name="obj">The native receiver.</param>
    /// <param name="selector">The Objective-C selector name.</param>
    /// <returns>The created object or native operation result.</returns>
    internal static nint Call(nint obj, string selector) => Send(obj, Selector(selector));

    /// <summary>Calls the native Cocoa or Metal operation with its ABI-compatible signature.</summary>
    /// <param name="obj">The native receiver.</param>
    /// <param name="selector">The Objective-C selector name.</param>
    /// <param name="arg">The native message argument.</param>
    /// <returns>The created object or native operation result.</returns>
    internal static nint Call(nint obj, string selector, nint arg) => Send(obj, Selector(selector), arg);

    /// <summary>Calls the native Cocoa or Metal operation with its ABI-compatible signature.</summary>
    /// <param name="name">The native runtime name.</param>
    /// <returns>The created object or native operation result.</returns>
    internal static nint Class(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return GetClass(name);
    }

    /// <summary>Calls the native Cocoa or Metal operation with its ABI-compatible signature.</summary>
    /// <param name="value">The managed text.</param>
    /// <returns>The created object or native operation result.</returns>
    internal static nint Text(string value) => String(Class("NSString"), Selector("stringWithUTF8String:"), value);

    /// <summary>Calls the native Cocoa or Metal operation with its ABI-compatible signature.</summary>
    /// <param name="obj">The native receiver.</param>
    internal static void Release(nint obj)
    {
        if (obj != 0)
        {
            Call(obj, "release");
        }
    }

    /// <summary>Native Cocoa value layout.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Super
    {
        /// <summary>The Objective-C dispatch pointer.</summary>
        internal nint Receiver;

        /// <summary>The Objective-C dispatch pointer.</summary>
        internal nint Superclass;
    }
}
