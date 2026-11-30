// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The owned <see cref="IObjectiveCRuntime"/> adapter: the single owner of <c>libobjc</c> and of Foundation's <c>NSLog</c>
/// in the native owner table. Its <c>LibraryImport</c> declarations are its own private members; every other class
/// reaches the runtime through the interface. It is <c>internal</c> with a <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed partial class ObjectiveCRuntime : IObjectiveCRuntime
{
    private const string Library = "/usr/lib/libobjc.A.dylib";

    // x86_64 returns a 32-byte CGRect through hidden memory and requires objc_msgSend_stret; arm64 has no
    // objc_msgSend_stret and returns CGRect, a homogeneous aggregate of four doubles, in registers through objc_msgSend.
    // The runtime exports objc_msgSend_stret exactly where the indirect convention applies.
    private static readonly bool RectReturnedIndirectly = NativeLibrary.TryGetExport(NativeLibrary.Load(Library), "objc_msgSend_stret", out _);

    // Private constructor (Wall 1): only this class constructs it.
    private ObjectiveCRuntime()
    {
    }

    /// <summary>Gets the runtime, as its interface.</summary>
    internal static IObjectiveCRuntime Shared { get; } = new ObjectiveCRuntime();

    /// <inheritdoc />
    public nint Class(string name) => GetClass(Required(name));

    /// <inheritdoc />
    public nint Selector(string name) => RegisterSelector(Required(name));

    /// <inheritdoc />
    public RetainedObject Own(nint value) => RetainedObject.Own(value, RetainedObject.Release.ObjectiveC);

    /// <inheritdoc />
    public RetainedObject OwnOnMainThread(nint value) => RetainedObject.Own(value, RetainedObject.Release.ObjectiveCOnMainThread);

    /// <inheritdoc />
    public void Release(nint value)
    {
        if (value != 0)
        {
            _ = Message(value, RegisterSelector("release"));
        }
    }

    /// <inheritdoc />
    public nint NewString(string text) => StringMessage(GetClass("NSString"), RegisterSelector("stringWithUTF8String:"), text);

    /// <inheritdoc />
    public void Log(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        // NSLog's argument is a format: each % is doubled so the line is written as given.
        LogFormat(NewString(text.Replace("%", "%%", StringComparison.Ordinal)));
    }

    /// <inheritdoc />
    public nint NewNumber(long value) => Message(GetClass("NSNumber"), RegisterSelector("numberWithLongLong:"), (nint)value);

    /// <inheritdoc />
    public string? ReadString(nint value) => Marshal.PtrToStringUTF8(Message(value, RegisterSelector("UTF8String")));

    /// <inheritdoc />
    public nint Call(nint receiver, string selector) => Message(receiver, RegisterSelector(selector));

    /// <inheritdoc />
    public nint Call(nint receiver, string selector, nint argument) => Message(receiver, RegisterSelector(selector), argument);

    /// <inheritdoc />
    public nint Call(RetainedObject receiver, string selector) => Message(receiver, RegisterSelector(selector));

    /// <inheritdoc />
    public nint Call(RetainedObject receiver, string selector, nint argument) => Message(receiver, RegisterSelector(selector), argument);

    /// <inheritdoc />
    public nint Send(nint receiver, nint selector, nint first, nint second) => Message(receiver, Required(selector), first, second);

    /// <inheritdoc />
    public nint Send(nint receiver, nint selector, RetainedObject first, nint second) => Message(receiver, Required(selector), first, second);

    /// <inheritdoc />
    public nint Send(nint receiver, nint selector, nint first, nint second, out nint error) =>
        ErrorMessage(receiver, Required(selector), first, second, out error);

    /// <inheritdoc />
    public nint Send(RetainedObject receiver, nint selector, RetainedObject argument) => Message(receiver, Required(selector), argument);

    /// <inheritdoc />
    public nint Send(RetainedObject receiver, nint selector, nint first, nint second, nint third) =>
        Message(receiver, Required(selector), first, second, third);

    /// <inheritdoc />
    public void Send(RetainedObject receiver, nint selector, CocoaSize size) => SizeMessage(receiver, Required(selector), size);

    /// <inheritdoc />
    public void Send(RetainedObject receiver, nint selector, PresentationTime time) => TimeMessage(receiver, Required(selector), time);

    /// <inheritdoc />
    public nint Send(nint receiver, nint selector, CocoaRect rect, nuint first, nuint second, byte flag) =>
        RectMessage(receiver, Required(selector), rect, first, second, flag);

    /// <inheritdoc />
    public nint Send(nint receiver, nint selector, nuint first, nuint second, nuint third, byte flag) =>
        UnsignedMessage(receiver, Required(selector), first, second, third, flag);

    /// <inheritdoc />
    public bool SendBool(nint receiver, nint selector) => BoolMessage(receiver, Required(selector)) != 0;

    /// <inheritdoc />
    public bool SendBool(RetainedObject receiver, nint selector) => BoolMessage(receiver, Required(selector)) != 0;

    /// <inheritdoc />
    public bool SendBool(RetainedObject receiver, nint selector, nint argument) => BoolMessage(receiver, Required(selector), argument) != 0;

    /// <inheritdoc />
    public bool SendBool(RetainedObject receiver, nint selector, RetainedObject argument) => BoolMessage(receiver, Required(selector), argument) != 0;

    /// <inheritdoc />
    public bool SendBool(RetainedObject receiver, nint selector, RetainedObject argument, PresentationTime time) =>
        BoolTimeMessage(receiver, Required(selector), argument, time) != 0;

    /// <inheritdoc />
    public double SendDouble(RetainedObject receiver, nint selector) => DoubleMessage(receiver, Required(selector));

    /// <inheritdoc />
    public CocoaPoint SendPoint(nint receiver, nint selector) => PointMessage(receiver, Required(selector));

    /// <inheritdoc />
    public CocoaRect SendRect(nint receiver, nint selector)
    {
        if (RectReturnedIndirectly)
        {
            RectMessageIndirect(out CocoaRect rect, receiver, Required(selector));
            return rect;
        }

        return RectMessageDirect(receiver, Required(selector));
    }

    /// <inheritdoc />
    public nint Protocol(string name) => GetProtocol(Required(name));

    /// <inheritdoc />
    public nint AllocateClass(nint superclass, string name) => AllocateClassPair(Required(superclass), Required(name), 0);

    /// <inheritdoc />
    public void RegisterClass(nint cls) => RegisterClassPair(Required(cls));

    /// <inheritdoc />
    public bool AddMethod(nint cls, nint selector, nint implementation, string types) =>
        AddMethodNative(Required(cls), Required(selector), Required(implementation), Required(types)) != 0;

    /// <inheritdoc />
    public bool AddProtocol(nint cls, nint protocol) => AddProtocolNative(Required(cls), Required(protocol)) != 0;

    /// <inheritdoc />
    public void SendSuper(nint receiver, nint superclass, nint selector, nint argument)
    {
        var target = new SuperTarget(receiver, Required(superclass));
        SuperMessage(ref target, Required(selector), argument);
    }

    /// <summary>
    /// Releases a retained object for <see cref="RetainedObject"/>. A main-thread object released anywhere but the main
    /// thread (the finalizer thread, after an abandoned window) is handed to the main thread with
    /// <c>performSelectorOnMainThread:</c>, so the thread affinity is kept by the owner of the reference.
    /// </summary>
    /// <param name="value">The retained reference.</param>
    /// <param name="mainThreadOnly">Whether the object must be released on the main thread.</param>
    internal static void ReleaseRetained(nint value, bool mainThreadOnly)
    {
        nint release = RegisterSelector("release");
        if (!mainThreadOnly || BoolMessage(GetClass("NSThread"), RegisterSelector("isMainThread")) != 0)
        {
            _ = Message(value, release);
        }
        else
        {
            _ = Message(value, RegisterSelector("performSelectorOnMainThread:withObject:waitUntilDone:"), release, 0, 0);
        }
    }

    // objc_msgSend with a zero selector crashes the process, and objc_getClass/sel_registerName need a name: the runtime
    // checks both before the native call.
    private static nint Required(nint selector)
    {
        ArgumentOutOfRangeException.ThrowIfZero(selector);
        return selector;
    }

    private static string Required(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return name;
    }

    [LibraryImport("/System/Library/Frameworks/Foundation.framework/Foundation", EntryPoint = "NSLog")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void LogFormat(nint format);

    [LibraryImport(Library, EntryPoint = "objc_getClass", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint GetClass(string name);

    [LibraryImport(Library, EntryPoint = "sel_registerName", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint RegisterSelector(string name);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint Message(nint receiver, nint selector);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint Message(nint receiver, nint selector, nint argument);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint Message(nint receiver, nint selector, nint first, nint second);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint Message(nint receiver, nint selector, nint first, nint second, nint third);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint Message(nint receiver, nint selector, RetainedObject first, nint second);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint Message(RetainedObject receiver, nint selector);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint Message(RetainedObject receiver, nint selector, nint argument);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint Message(RetainedObject receiver, nint selector, RetainedObject argument);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint Message(RetainedObject receiver, nint selector, nint first, nint second, nint third);

    [LibraryImport(Library, EntryPoint = "objc_msgSend", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint StringMessage(nint receiver, nint selector, string text);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint ErrorMessage(nint receiver, nint selector, nint first, nint second, out nint error);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void SizeMessage(RetainedObject receiver, nint selector, CocoaSize size);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void TimeMessage(RetainedObject receiver, nint selector, PresentationTime time);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint RectMessage(nint receiver, nint selector, CocoaRect rect, nuint first, nuint second, byte flag);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint UnsignedMessage(nint receiver, nint selector, nuint first, nuint second, nuint third, byte flag);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial byte BoolMessage(nint receiver, nint selector);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial byte BoolMessage(RetainedObject receiver, nint selector);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial byte BoolMessage(RetainedObject receiver, nint selector, nint argument);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial byte BoolMessage(RetainedObject receiver, nint selector, RetainedObject argument);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial byte BoolTimeMessage(RetainedObject receiver, nint selector, RetainedObject argument, PresentationTime time);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial double DoubleMessage(RetainedObject receiver, nint selector);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial CocoaPoint PointMessage(nint receiver, nint selector);

    [LibraryImport(Library, EntryPoint = "objc_msgSend_stret")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void RectMessageIndirect(out CocoaRect rect, nint receiver, nint selector);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial CocoaRect RectMessageDirect(nint receiver, nint selector);

    [LibraryImport(Library, EntryPoint = "objc_msgSendSuper")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void SuperMessage(ref SuperTarget target, nint selector, nint argument);

    [LibraryImport(Library, EntryPoint = "objc_getProtocol", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint GetProtocol(string name);

    [LibraryImport(Library, EntryPoint = "class_addProtocol")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial byte AddProtocolNative(nint cls, nint protocol);

    [LibraryImport(Library, EntryPoint = "objc_allocateClassPair", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint AllocateClassPair(nint superclass, string name, nuint extraBytes);

    [LibraryImport(Library, EntryPoint = "objc_registerClassPair")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void RegisterClassPair(nint cls);

    [LibraryImport(Library, EntryPoint = "class_addMethod", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial byte AddMethodNative(nint cls, nint selector, nint implementation, string types);

    /// <summary>The <c>objc_super</c> record <c>objc_msgSendSuper</c> dispatches through.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private readonly struct SuperTarget
    {
        private readonly nint _receiver;
        private readonly nint _superclass;

        internal SuperTarget(nint receiver, nint superclass)
        {
            _receiver = receiver;
            _superclass = superclass;
        }
    }
}
