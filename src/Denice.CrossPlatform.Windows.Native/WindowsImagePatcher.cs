// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The owned <see cref="IImagePatcher"/> adapter: the single owner of <c>kernel32</c>'s <c>GetModuleHandleW</c> in the
/// native owner table. Its <c>LibraryImport</c> declaration is its own private member. It is <c>internal</c> with a
/// <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed partial class WindowsImagePatcher : IImagePatcher
{
    // Private constructor (Wall 1): only this class constructs it.
    private WindowsImagePatcher()
    {
    }

    /// <summary>Gets the loaded-module owner, as its interface.</summary>
    internal static IImagePatcher Shared { get; } = new WindowsImagePatcher();

    /// <inheritdoc />
    public nint FindModule(string? name)
    {
        // An empty name is no module; null is the process executable.
        if (name is { Length: 0 })
        {
            throw new ArgumentException("A module name is not empty.", nameof(name));
        }

        return GetModuleHandle(name);
    }

    [LibraryImport("kernel32", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint GetModuleHandle(string? name);
}
