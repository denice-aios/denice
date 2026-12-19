// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The <see cref="IKernelFiles"/> owner: the kernel file calls the Windows file system makes. A version pointer is a
/// directory symlink, and neither <c>MoveFileEx</c> nor <c>FileRenameInfoEx</c> can rename over a directory, so re-pointing
/// an existing link rewrites its reparse data in place: the link is opened itself (<c>FILE_FLAG_OPEN_REPARSE_POINT |
/// FILE_FLAG_BACKUP_SEMANTICS</c>) and given the new target with <c>DeviceIoControl(FSCTL_SET_REPARSE_POINT)</c>, atomic
/// and never momentarily absent (windows-atomic-repoint). Bindings use the Unicode (<c>*W</c>) entry point with UTF-16
/// marshalling, <c>SetLastError</c>, a System32-only search path, and explicit bool-return marshalling (scan-resolutions
/// #2, Tim approved 2026-08-09). Made only in <see cref="Registration.Register"/>.
/// </summary>
internal sealed partial class KernelFiles : IKernelFiles
{
    // Right to write data/attributes, required to set a reparse point and to lock a file.
    private const uint GenericWrite = 0x40000000;

    // FILE_READ_ATTRIBUTES: the minimal right needed to query a directory's case-sensitivity flag.
    private const uint FileReadAttributes = 0x00000080;

    // FileCaseSensitiveInfo: the FILE_INFO_BY_HANDLE_CLASS value (23) that reads the per-directory case-sensitivity flag.
    private const int FileCaseSensitiveInfo = 23;

    // FILE_CS_FLAG_CASE_SENSITIVE_DIR: the flag in FILE_CASE_SENSITIVE_INFO set when the directory is case-sensitive.
    private const uint FileCsFlagCaseSensitiveDir = 0x00000001;

    // FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE.
    private const uint FileShareReadWriteDelete = 0x00000001 | 0x00000002 | 0x00000004;

    // OPEN_EXISTING: open only if it already exists; OPEN_ALWAYS: open, creating it when absent.
    private const uint OpenExisting = 3;
    private const uint OpenAlways = 4;

    // FILE_ATTRIBUTE_NORMAL: a plain file.
    private const uint FileAttributeNormal = 0x00000080;

    // LOCKFILE_EXCLUSIVE_LOCK | LOCKFILE_FAIL_IMMEDIATELY: an exclusive lock, returning at once instead of waiting.
    private const uint LockfileExclusiveLock = 0x00000002;
    private const uint LockfileFailImmediately = 0x00000001;

    // FILE_FLAG_BACKUP_SEMANTICS: required to obtain a handle to a directory (a directory symlink).
    private const uint FileFlagBackupSemantics = 0x02000000;

    // FILE_FLAG_OPEN_REPARSE_POINT: open the link itself rather than following it to its target.
    private const uint FileFlagOpenReparsePoint = 0x00200000;

    // FSCTL_SET_REPARSE_POINT: rewrites a reparse point's data in place.
    private const uint FsctlSetReparsePoint = 0x000900A4;

    /// <summary>Initializes a new instance of the <see cref="KernelFiles"/> class.</summary>
    internal KernelFiles()
    {
    }

    /// <inheritdoc />
    public SafeFileHandle OpenLockFile(string path, out int win32Error) =>
        Open(path, GenericWrite, OpenAlways, FileAttributeNormal, out win32Error);

    /// <inheritdoc />
    public bool TryLockWholeFile(SafeFileHandle file, out int win32Error)
    {
        // The OVERLAPPED structure only carries the range's start offset (zero); the call completes at once
        // (LOCKFILE_FAIL_IMMEDIATELY on a synchronous handle), so it lives on the stack.
        var overlapped = default(Overlapped);
        bool locked = LockFileEx(file, LockfileExclusiveLock | LockfileFailImmediately, 0, uint.MaxValue, uint.MaxValue, ref overlapped);
        win32Error = locked ? 0 : Marshal.GetLastPInvokeError();
        return locked;
    }

    /// <inheritdoc />
    public SafeFileHandle OpenLinkForReparseWrite(string linkPath, out int win32Error) =>
        Open(linkPath, GenericWrite, OpenExisting, FileFlagBackupSemantics | FileFlagOpenReparsePoint, out win32Error);

    /// <inheritdoc />
    public bool TrySetReparsePoint(SafeFileHandle link, byte[] reparseData, out int win32Error)
    {
        ArgumentNullException.ThrowIfNull(reparseData);
        bool set = DeviceIoControl(link, FsctlSetReparsePoint, reparseData, (uint)reparseData.Length, null, 0, out _, IntPtr.Zero);
        win32Error = set ? 0 : Marshal.GetLastPInvokeError();
        return set;
    }

    /// <inheritdoc />
    public bool TryReadCaseSensitive(string path, out bool caseSensitive)
    {
        caseSensitive = false;
        using SafeFileHandle handle = Open(path, FileReadAttributes, OpenExisting, FileFlagBackupSemantics, out _);
        if (handle.IsInvalid || !GetFileInformationByHandleEx(handle, FileCaseSensitiveInfo, out uint flags, sizeof(uint)))
        {
            return false;
        }

        caseSensitive = (flags & FileCsFlagCaseSensitiveDir) != 0;
        return true;
    }

    // Opens an entry with all sharing allowed, reading the Win32 error at once when the open failed.
    private static SafeFileHandle Open(string path, uint access, uint disposition, uint flags, out int win32Error)
    {
        SafeFileHandle handle = CreateFile(path, access, FileShareReadWriteDelete, IntPtr.Zero, disposition, flags, IntPtr.Zero);
        win32Error = handle.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
        return handle;
    }

    // CreateFileW: a handle to the entry, invalid on failure with the last Win32 error set.
    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial SafeFileHandle CreateFile(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    // DeviceIoControl: sends a control code (here FSCTL_SET_REPARSE_POINT) synchronously.
    [LibraryImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(
        SafeFileHandle device,
        uint ioControlCode,
        byte[]? inBuffer,
        uint inBufferSize,
        byte[]? outBuffer,
        uint outBufferSize,
        out uint bytesReturned,
        IntPtr overlapped);

    // LockFileEx: locks a byte range of an open file, the lock Rust's File::lock takes on Windows.
    [LibraryImport("kernel32.dll", EntryPoint = "LockFileEx", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool LockFileEx(
        SafeFileHandle file,
        uint flags,
        uint reserved,
        uint bytesToLockLow,
        uint bytesToLockHigh,
        ref Overlapped overlapped);

    // GetFileInformationByHandleEx: reads FileCaseSensitiveInfo, whose FILE_CASE_SENSITIVE_INFO payload is one ULONG of flags.
    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(
        SafeFileHandle handle,
        int fileInformationClass,
        out uint fileInformation,
        uint bufferSize);
}
