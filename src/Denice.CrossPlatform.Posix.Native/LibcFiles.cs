// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Posix.Native;

/// <summary>
/// The <see cref="ILibcFiles"/> owner: libc's <c>rename</c>, <c>open</c> and <c>flock</c>, the same libc symbols on macOS and
/// Linux. It is <c>internal</c>, made only in the assembly's Register method and handed out only as its interface.
/// </summary>
internal sealed partial class LibcFiles : ILibcFiles
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LibcFiles"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal LibcFiles()
    {
    }

    /// <inheritdoc />
    public int Rename(string oldPath, string newPath) => RenameEntry(oldPath, newPath) == 0 ? 0 : Marshal.GetLastPInvokeError();

    /// <inheritdoc />
    public SafeFileHandle Open(string path, int flags, out int errno)
    {
        SafeFileHandle handle = OpenFile(path, flags);
        errno = handle.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
        return handle;
    }

    /// <inheritdoc />
    public int Lock(SafeFileHandle handle, int operation) => LockFile(handle, operation) == 0 ? 0 : Marshal.GetLastPInvokeError();

    // rename(2): atomically replaces an existing symlink with another — how a version pointer is flipped without a window
    // where it is absent. The managed File.Move/Directory.Move APIs do not replace a directory symlink atomically. Zero on
    // success; non-zero with errno set on failure.
    [LibraryImport("libc", EntryPoint = "rename", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int RenameEntry(string oldPath, string newPath);

    // open(2) without O_CREAT, so with no mode argument (the variadic call is made with its fixed arguments only). The
    // descriptor is closed when disposed; invalid with errno set on failure.
    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial SafeFileHandle OpenFile(string path, int flags);

    // flock(2): zero on success, minus one with errno set on failure.
    [LibraryImport("libc", EntryPoint = "flock", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int LockFile(SafeFileHandle handle, int operation);
}
