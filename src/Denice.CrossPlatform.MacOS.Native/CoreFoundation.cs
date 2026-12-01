// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The owned <see cref="ICoreFoundation"/> adapter: the single owner of the <c>CoreFoundation</c> framework in the native
/// owner table. Its <c>LibraryImport</c> declarations are its own private members. It is <c>internal</c> with a
/// <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed unsafe partial class CoreFoundation : ICoreFoundation
{
    private const string Library = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    // Private constructor (Wall 1): only this class constructs it.
    private CoreFoundation()
    {
    }

    /// <summary>Gets the Core Foundation owner, as its interface.</summary>
    internal static ICoreFoundation Shared { get; } = new CoreFoundation();

    /// <inheritdoc />
    public RetainedObject Own(nint value) => RetainedObject.Own(value, RetainedObject.Release.CoreFoundation);

    /// <inheritdoc />
    public RetainedObject Retain(RetainedObject value) => Own(CFRetain(value));

    /// <inheritdoc />
    public RetainedObject CreateFileUrl(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(path);
        return Own(CFURLCreateFromFileSystemRepresentation(0, utf8, utf8.Length, isDirectory: false));
    }

    /// <inheritdoc />
    public nint DictionaryValue(RetainedObject dictionary, nint key)
    {
        ArgumentNullException.ThrowIfNull(dictionary);
        return CFDictionaryGetValue(dictionary, Required(key));
    }

    /// <inheritdoc />
    public long ArrayCount(nint array) => CFArrayGetCount(Required(array));

    /// <inheritdoc />
    public nint ArrayValue(nint array, long index) => CFArrayGetValueAtIndex(Required(array), index);

    /// <inheritdoc />
    public byte[] CopyBytes(RetainedObject data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return new ReadOnlySpan<byte>((void*)CFDataGetBytePtr(data), checked((int)CFDataGetLength(data))).ToArray();
    }

    /// <summary>Releases a retained Core Foundation object for <see cref="RetainedObject"/>; zero is ignored, because
    /// <c>CFRelease(NULL)</c> crashes the process.</summary>
    /// <param name="value">The retained reference.</param>
    internal static void ReleaseRetained(nint value)
    {
        if (value != 0)
        {
            CFRelease(value);
        }
    }

    // A zero Core Foundation reference crashes the process; the owner checks before the native call.
    private static nint Required(nint value)
    {
        ArgumentOutOfRangeException.ThrowIfZero(value);
        return value;
    }

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CFRetain(RetainedObject value);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CFURLCreateFromFileSystemRepresentation(
        nint allocator,
        byte[] buffer,
        long bufferLength,
        [MarshalAs(UnmanagedType.I1)] bool isDirectory);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CFDictionaryGetValue(RetainedObject dictionary, nint key);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial long CFArrayGetCount(nint array);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CFArrayGetValueAtIndex(nint array, long index);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial long CFDataGetLength(RetainedObject data);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CFDataGetBytePtr(RetainedObject data);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void CFRelease(nint value);
}
