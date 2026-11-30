// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The owned <see cref="ICoreFoundation"/> adapter: the single owner of the <c>CoreFoundation</c> framework in the native
/// owner table. Its <c>LibraryImport</c> declarations are its own private members. It is <c>internal</c> with a
/// <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed partial class CoreFoundation : ICoreFoundation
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

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CFRetain(RetainedObject value);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void CFRelease(nint value);
}
