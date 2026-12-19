// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The <see cref="ILibcFileCalls"/> owner: libc's <c>openat</c> and <c>lseek</c>, with the errno each sets read here. Made
/// only in the assembly's Register method and handed out only as its interface.
/// </summary>
internal sealed partial class LibcFileCalls : ILibcFileCalls
{
    // openat(2) AT_FDCWD on Linux (fcntl.h: -100): a relative path is resolved against the working directory.
    private const int WorkingDirectory = -100;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibcFileCalls"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal LibcFileCalls()
    {
    }

    /// <inheritdoc />
    public SafeFileHandle OpenRelative(string path, int flags, uint mode, out int errno)
    {
        SafeFileHandle handle = OpenAt(WorkingDirectory, path, flags, mode);
        errno = handle.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
        return handle;
    }

    /// <inheritdoc />
    public long Seek(SafeFileHandle handle, long offset, int origin, out int errno)
    {
        long position = SeekDescriptor(handle, offset, origin);
        errno = position < 0 ? Marshal.GetLastPInvokeError() : 0;
        return position;
    }

    // openat(2) with an explicit creation mode: the owned descriptor, or an invalid handle with errno set.
    [LibraryImport("libc", EntryPoint = "openat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial SafeFileHandle OpenAt(int directory, string path, int flags, uint mode);

    // lseek(2): moves the file offset of the opened descriptor. The new position, or minus one with errno set.
    [LibraryImport("libc", EntryPoint = "lseek", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial long SeekDescriptor(SafeFileHandle handle, long offset, int origin);
}
