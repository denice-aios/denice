// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The owned <see cref="IObjectiveCRuntime"/> adapter: the single owner of <c>libobjc</c>, of Foundation's <c>NSLog</c>
/// and of libSystem's <c>free</c> and <c>_NSConcreteGlobalBlock</c> in the native owner table. Its <c>LibraryImport</c> declarations are its own private members; every other class
/// reaches the runtime through the interface. It is <c>internal</c>, made only in its assembly's <c>Registration.Register</c> and handed out only as its interface.
/// </summary>
internal sealed unsafe partial class ObjectiveCRuntime : IObjectiveCRuntime
{
    private const string Library = "/usr/lib/libobjc.A.dylib";
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";
    private const int BlockIsGlobal = 1 << 28;
    private const int BlockHasSignature = 1 << 30;
    private const int BlockSize = 32;
    private const int DescriptorSize = 3 * 8;

    // Kept for the process (NativeOwnerTable.KeepsForProcess): loaded on first use and never unloaded.
    private static readonly Lazy<nint> LibObjCLibrary = new(() => NativeLibrary.Load(Library));

    // x86_64 returns a 32-byte CGRect through hidden memory and requires objc_msgSend_stret; arm64 has no
    // objc_msgSend_stret and returns CGRect, a homogeneous aggregate of four doubles, in registers through objc_msgSend.
    // The runtime exports objc_msgSend_stret exactly where the indirect convention applies.
    private static readonly bool RectReturnedIndirectly = NativeLibrary.TryGetExport(LibObjCLibrary.Value, "objc_msgSend_stret", out _);

    // Kept for the process (NativeOwnerTable.KeepsForProcess): loaded on first use and never unloaded.
    private static readonly Lazy<nint> LibSystemLibrary = new(() => NativeLibrary.Load(LibSystem));

    /// <summary>
    /// Initializes a new instance of the <see cref="ObjectiveCRuntime"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal ObjectiveCRuntime()
    {
    }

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
    public void Send(nint receiver, nint selector, RetainedObject first, ulong value) => UnsignedLongMessage(receiver, Required(selector), first, value);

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
    public nint Send(nint receiver, nint selector, nint first, nint second, nint third) =>
        Message(receiver, Required(selector), first, second, third);

    /// <inheritdoc />
    public nint Send(nint receiver, nint selector, nint first, nint second, nint third, nint fourth) =>
        Message(receiver, Required(selector), first, second, third, fourth);

    /// <inheritdoc />
    public void Send(nint receiver, nint selector, nint first, CocoaRange range, nint second) =>
        RangeArgumentMessage(receiver, Required(selector), first, range, second);

    /// <inheritdoc />
    public bool SendBool(nint receiver, nint selector) => BoolMessage(receiver, Required(selector)) != 0;

    /// <inheritdoc />
    public bool SendBool(nint receiver, nint selector, nint argument) => BoolMessage(receiver, Required(selector), argument) != 0;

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
    public double SendDouble(nint receiver, nint selector) => DoubleMessage(receiver, Required(selector));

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

    /// <inheritdoc />
    public CocoaRange SendRange(nint receiver, nint selector) => RangeMessage(receiver, Required(selector));

    /// <inheritdoc />
    public nint InstanceMethod(nint cls, nint selector) => GetInstanceMethod(Required(cls), Required(selector));

    /// <inheritdoc />
    public nint MethodImplementation(nint cls, nint selector) => GetMethodImplementation(Required(cls), Required(selector));

    /// <inheritdoc />
    public IReadOnlyList<ReplacedMethod> ReplaceMethods(nint cls, IReadOnlyList<MethodReplacement> replacements)
    {
        ArgumentNullException.ThrowIfNull(replacements);
        nint list = CopyMethodList(Required(cls), out uint count);
        try
        {
            var methods = new ReadOnlySpan<nint>((void*)list, (int)count);
            var replaced = new List<ReplacedMethod>();
            foreach (MethodReplacement replacement in replacements)
            {
                foreach (nint method in methods)
                {
                    if (MethodName(method) == replacement.Selector && GetImplementation(method) != replacement.Implementation)
                    {
                        replaced.Add(new ReplacedMethod(method, SetImplementation(method, replacement.Implementation)));
                    }
                }
            }

            return replaced;
        }
        finally
        {
            Free(list);
        }
    }

    /// <inheritdoc />
    public void RestoreMethods(IReadOnlyList<ReplacedMethod> replaced)
    {
        ArgumentNullException.ThrowIfNull(replaced);
        for (int index = replaced.Count - 1; index >= 0; index--)
        {
            _ = SetImplementation(replaced[index].Method, replaced[index].Original);
        }
    }

    /// <inheritdoc />
    public nint GlobalBlock(nint invoke, string signature)
    {
        ArgumentOutOfRangeException.ThrowIfZero(invoke);
        ArgumentException.ThrowIfNullOrEmpty(signature);

        // A global block: isa, flags, reserved, invoke, descriptor {reserved, size, signature}; one allocation holds the
        // block, its descriptor and its signature text, so freeing the block frees all three.
        byte[] text = System.Text.Encoding.UTF8.GetBytes(signature + "\0");
        nint block = Marshal.AllocHGlobal(BlockSize + DescriptorSize + text.Length);
        nint descriptor = block + BlockSize;
        nint types = descriptor + DescriptorSize;
        text.CopyTo(new Span<byte>((void*)types, text.Length));
        *(nint*)descriptor = 0;
        *(nint*)(descriptor + 8) = BlockSize;
        *(nint*)(descriptor + 16) = types;
        *(nint*)block = NativeLibrary.GetExport(LibSystemLibrary.Value, "_NSConcreteGlobalBlock");
        *(int*)(block + 8) = BlockIsGlobal | BlockHasSignature;
        *(int*)(block + 12) = 0;
        *(nint*)(block + 16) = invoke;
        *(nint*)(block + 24) = descriptor;
        return block;
    }

    /// <inheritdoc />
    public void FreeGlobalBlock(nint block)
    {
        if (block != 0)
        {
            Marshal.FreeHGlobal(block);
        }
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
    private static partial nint Message(nint receiver, nint selector, nint first, nint second, nint third, nint fourth);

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
    private static partial void UnsignedLongMessage(nint receiver, nint selector, RetainedObject first, ulong value);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial byte BoolMessage(nint receiver, nint selector);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial byte BoolMessage(nint receiver, nint selector, nint argument);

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
    private static partial double DoubleMessage(nint receiver, nint selector);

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

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void RangeArgumentMessage(nint receiver, nint selector, nint first, CocoaRange range, nint second);

    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial CocoaRange RangeMessage(nint receiver, nint selector);

    [LibraryImport(Library, EntryPoint = "class_getInstanceMethod")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint GetInstanceMethod(nint cls, nint selector);

    [LibraryImport(Library, EntryPoint = "class_getMethodImplementation")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint GetMethodImplementation(nint cls, nint selector);

    [LibraryImport(Library, EntryPoint = "class_copyMethodList")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CopyMethodList(nint cls, out uint count);

    [LibraryImport(Library, EntryPoint = "method_getName")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint MethodName(nint method);

    [LibraryImport(Library, EntryPoint = "method_getImplementation")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint GetImplementation(nint method);

    [LibraryImport(Library, EntryPoint = "method_setImplementation")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint SetImplementation(nint method, nint implementation);

    [LibraryImport(LibSystem, EntryPoint = "free")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void Free(nint memory);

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
