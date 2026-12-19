// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The owner of libc's <c>openat</c> and <c>lseek</c>, the calls the Linux POSIX variant creates the recording file with: an
/// open relative to the working directory with an explicit creation mode, and a move of an open descriptor's offset. Each
/// returns the call's errno instead of leaving it for the caller to read.
/// </summary>
public interface ILibcFileCalls
{
    /// <summary>Opens <paramref name="path"/> relative to the working directory (<c>openat(AT_FDCWD, ...)</c>).</summary>
    /// <param name="path">The path.</param>
    /// <param name="flags">The <c>open(2)</c> flags.</param>
    /// <param name="mode">The creation mode, filtered by the process umask.</param>
    /// <param name="errno">The errno when the open failed; zero otherwise.</param>
    /// <returns>The owned descriptor; invalid when the open failed.</returns>
    SafeFileHandle OpenRelative(string path, int flags, uint mode, out int errno);

    /// <summary>Moves the file offset of <paramref name="handle"/> (<c>lseek(2)</c>).</summary>
    /// <param name="handle">The open descriptor.</param>
    /// <param name="offset">The offset.</param>
    /// <param name="origin">Where the offset counts from (<c>SEEK_SET</c> is zero).</param>
    /// <param name="errno">The errno when the move failed; zero otherwise.</param>
    /// <returns>The new offset, or minus one when the move failed.</returns>
    long Seek(SafeFileHandle handle, long offset, int origin, out int errno);
}
