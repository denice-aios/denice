// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The kernel file-call owner (<c>kernel32.dll</c>'s <c>CreateFileW</c>, <c>DeviceIoControl</c>, <c>LockFileEx</c> and
/// <c>GetFileInformationByHandleEx</c>): the one owner of those calls in the native owner table. The Windows file system
/// opens its lock file and locks it, re-points a version link by rewriting its reparse data in place, and reads a
/// directory's case-sensitivity flag through it. Each call reads the last Win32 error itself, so a failure comes back as
/// that error.
/// </summary>
public interface IKernelFiles
{
    /// <summary>
    /// Opens the lock file for writing, creating it when absent, with all sharing allowed (<c>CreateFileW</c>,
    /// <c>OPEN_ALWAYS</c>): how Rust's <c>OpenOptions::new().create(true).write(true)</c> opens it.
    /// </summary>
    /// <param name="path">The lock file's path.</param>
    /// <param name="win32Error">The Win32 error when the open failed; zero otherwise.</param>
    /// <returns>The handle, which the caller disposes; <see cref="System.Runtime.InteropServices.SafeHandle.IsInvalid"/>
    /// when the open failed.</returns>
    SafeFileHandle OpenLockFile(string path, out int win32Error);

    /// <summary>
    /// Takes an exclusive lock on the whole file at once, without waiting (<c>LockFileEx</c> from offset 0 over
    /// 2^64-1 bytes, the range Rust's <c>File::try_lock</c> locks).
    /// </summary>
    /// <param name="file">The open file.</param>
    /// <param name="win32Error">The Win32 error when the lock was not taken; zero otherwise.</param>
    /// <returns><see langword="true"/> when the lock was taken.</returns>
    bool TryLockWholeFile(SafeFileHandle file, out int win32Error);

    /// <summary>
    /// Opens an existing link itself (not its target) for writing its reparse data (<c>CreateFileW</c> with
    /// <c>FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS</c>).
    /// </summary>
    /// <param name="linkPath">The link's path.</param>
    /// <param name="win32Error">The Win32 error when the open failed; zero otherwise.</param>
    /// <returns>The handle, which the caller disposes; invalid when the open failed.</returns>
    SafeFileHandle OpenLinkForReparseWrite(string linkPath, out int win32Error);

    /// <summary>Rewrites an open link's reparse data in place (<c>DeviceIoControl(FSCTL_SET_REPARSE_POINT)</c>).</summary>
    /// <param name="link">The link, opened with <see cref="OpenLinkForReparseWrite"/>.</param>
    /// <param name="reparseData">The new <c>REPARSE_DATA_BUFFER</c>.</param>
    /// <param name="win32Error">The Win32 error when the rewrite failed; zero otherwise.</param>
    /// <returns><see langword="true"/> when the reparse data was rewritten.</returns>
    bool TrySetReparsePoint(SafeFileHandle link, byte[] reparseData, out int win32Error);

    /// <summary>
    /// Reads a directory's NTFS case-sensitivity flag (<c>GetFileInformationByHandleEx(FileCaseSensitiveInfo)</c> on a
    /// handle opened with <c>FILE_READ_ATTRIBUTES</c> and <c>FILE_FLAG_BACKUP_SEMANTICS</c>).
    /// </summary>
    /// <param name="path">The directory.</param>
    /// <param name="caseSensitive">Whether the directory is case-sensitive, when the flag could be read.</param>
    /// <returns><see langword="false"/> when the directory could not be opened or the query is unsupported.</returns>
    bool TryReadCaseSensitive(string path, out bool caseSensitive);
}
