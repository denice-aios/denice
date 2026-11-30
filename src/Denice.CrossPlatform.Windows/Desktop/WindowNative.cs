// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

// Every P/Invoke of this assembly searches only the safe directories (moved here when ANGLE's bindings moved to
// Denice.CrossPlatform.Windows.Hardware, which declares the same for its own).
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>The module-handle binding the desktop window registers its class with; user32 and shcore are IWin32Window's (Denice.CrossPlatform.Windows.Native).</summary>
internal static partial class WindowNative
{
    /// <summary>Invokes GetModuleHandleW.</summary>
    /// <param name="name">The native name argument.</param>
    /// <returns>The Win32 operation result.</returns>
    [LibraryImport("kernel32", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint Module(string? name);
}
