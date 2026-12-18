// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Posix.Native;

/// <summary>
/// The libc file calls the shared POSIX file system makes, the same on macOS and Linux: the one owner of libc's
/// <c>rename</c>, <c>open</c> and <c>flock</c> in the native owner table. Each reports a failure with its <c>errno</c>.
/// </summary>
public interface ILibcFiles
{
    /// <summary>
    /// Renames <paramref name="oldPath"/> to <paramref name="newPath"/> (<c>rename(2)</c>), atomically replacing an existing
    /// entry at <paramref name="newPath"/>, a symbolic link included.
    /// </summary>
    /// <param name="oldPath">The entry to rename.</param>
    /// <param name="newPath">Its new path.</param>
    /// <returns>Zero on success; otherwise the <c>errno</c> of the failure.</returns>
    int Rename(string oldPath, string newPath);

    /// <summary>Opens an existing file (<c>open(2)</c> without <c>O_CREAT</c>, so with no mode argument).</summary>
    /// <param name="path">The file.</param>
    /// <param name="flags">The <c>open(2)</c> flags.</param>
    /// <param name="errno">The <c>errno</c> of a failure; zero on success.</param>
    /// <returns>The descriptor, closed when disposed; invalid on failure.</returns>
    SafeFileHandle Open(string path, int flags, out int errno);

    /// <summary>Applies or removes an advisory lock on an open file (<c>flock(2)</c>), the lock Rust's <c>File::lock</c> takes.</summary>
    /// <param name="handle">The open file.</param>
    /// <param name="operation">The <c>flock(2)</c> operation (<c>LOCK_EX</c>, <c>LOCK_NB</c>, ...).</param>
    /// <returns>Zero on success; otherwise the <c>errno</c> of the failure.</returns>
    int Lock(SafeFileHandle handle, int operation);
}
