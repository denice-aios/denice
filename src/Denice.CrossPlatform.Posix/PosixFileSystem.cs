// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Denice.Abstractions.Contracts;
using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Posix;

/// <summary>
/// The POSIX implementation of <see cref="IPlatformFileSystem"/>: the one per-OS owner of the OS-divergent
/// primitives (DN0101, ag0101-one-owner-per-os) — the symlink reads, the libc <c>rename</c> atomic re-point, the POSIX
/// executable bit, the raw directory separator, and the native case-sensitivity query. This is the ONE shared POSIX
/// implementation, compiled once into <c>Denice.CrossPlatform.Posix</c> and used by macOS and Linux (core-layering
/// design, step 13). What differs between the two kernels — the per-user data folder, the native case-sensitivity
/// query, the code-signature check, and the open/errno constants — comes from the injected <see cref="IPosixVariant"/>
/// that each POSIX per-OS assembly implements. Its libc bindings are private members of this owner class (the native
/// owner table's libc file-call row). Only the Windows impl, which needs an in-place reparse re-point, is written
/// separately. Its
/// OS-UNIFORM operations (create a directory, delete a file, existence checks, the case-sensitivity fallback probe) are
/// NOT authored here — they go through the injected <see cref="PlatformFileSystemShared"/>, which routes each through an
/// owned adapter, so this class makes no raw OS-uniform filesystem call. It obtains <c>*Info</c> views through the
/// injected <see cref="IFileInfoFactory"/> seam. The executable-flag methods read and write the Unix file mode; the OS
/// guard on each states the impl runs only on POSIX, which lets the managed Unix-mode calls be reached and satisfies the
/// platform compatibility analyzer without a suppression.
/// </summary>
internal sealed partial class PosixFileSystem : PlatformFileSystemBase, IPlatformFileSystem
{
    /// <summary>open(2) O_RDWR: the same value on macOS and Linux.</summary>
    internal const int OpenReadWrite = 2;

    private const UnixFileMode ExecuteBits =
        UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    // flock(2) LOCK_EX / LOCK_NB: the same values on macOS and Linux.
    private const int LockExclusive = 2;
    private const int LockNonBlocking = 4;

    private const string WindowsNotSupported =
        "The POSIX file system implementation does not run on Windows; the executable bit is a POSIX concept.";

    private readonly PlatformFileSystemShared _shared;
    private readonly IFileInfoFactory _factory;
    private readonly IPosixVariant _variant;

    // Private constructor (DN0003): the per-OS PlatformServices.Create() is the only thing that builds it, through
    // Create().
    private PosixFileSystem(PlatformFileSystemShared shared, IFileInfoFactory factory, IPosixVariant variant)
    {
        _shared = shared;
        _factory = factory;
        _variant = variant;
    }

    /// <inheritdoc/>
    // The BCL already gives the answer; this is now an owned read of the raw Path.DirectorySeparatorChar field
    // (DN0020 owner: the IPlatformFileSystem implementers), not a hardcode.
    public char DirectorySeparator => Path.DirectorySeparatorChar;

    /// <inheritdoc />
    public UserDataFolder UserDataFolder => _variant.UserDataFolder;

    /// <inheritdoc />
    public CodeSignatureFormat CodeSignatureFormat => _variant.CodeSignatureFormat;

    /// <inheritdoc />
    // The wrapper factory this per-OS class injects directly (fileinfo-factory-breaks-the-cycle); the shared base reads
    // the OS-uniform symlink target through it, so IsLinkTarget/ReadLinkTarget live once on the base, not here.
    protected override IFileInfoFactory Factory => _factory;

    /// <inheritdoc/>
    public void MakeLinkTarget(string linkPath, string relativeTarget)
    {
        _shared.RefuseIfRealEntry(linkPath, "point", IsLinkTarget(linkPath));
        _shared.CreateDirectory(Path.GetDirectoryName(linkPath)!);

        // Write the new link to a unique temporary sibling in the same directory (so the rename stays on one
        // filesystem), then rename it over the destination. rename(2) replaces an existing symlink atomically, so
        // the link at linkPath is never momentarily absent — and creating over an absent destination just creates
        // it. The temporary is consumed by the rename, so no stray sibling is ever left behind.
        string temporaryPath = _shared.TemporarySiblingPath(linkPath);
        TryRemoveLink(temporaryPath);
        Directory.CreateSymbolicLink(temporaryPath, relativeTarget);

        if (Rename(temporaryPath, linkPath) != 0)
        {
            int error = Marshal.GetLastPInvokeError();
            TryRemoveLink(temporaryPath);
            throw new IOException(
                $"Failed to atomically point '{linkPath}' at '{relativeTarget}' (errno {error}).");
        }
    }

    /// <inheritdoc/>
    public void RemoveLinkTarget(string linkPath)
    {
        _shared.RefuseIfRealEntry(linkPath, "remove", IsLinkTarget(linkPath));

        // On POSIX, deleting a symlink unlinks the link itself and never follows it, so the target and its contents
        // are untouched. The owned file-delete maps to unlink(2) and removes a link to a directory as well as a link to
        // a file. A no-op when the link is already absent.
        _shared.DeleteFile(linkPath);
    }

    /// <inheritdoc/>
    public bool NeedsExecutableFlag() => true;

    /// <inheritdoc/>
    public bool IsExecutable(string path)
    {
        if (!IsPosix())
        {
            throw new PlatformNotSupportedException(WindowsNotSupported);
        }

        return (File.GetUnixFileMode(path) & UnixFileMode.UserExecute) != UnixFileMode.None;
    }

    /// <inheritdoc/>
    public void MakeExecutable(string path)
    {
        if (!IsPosix())
        {
            throw new PlatformNotSupportedException(WindowsNotSupported);
        }

        File.SetUnixFileMode(path, File.GetUnixFileMode(path) | ExecuteBits);
    }

    /// <inheritdoc/>
    public void MakeNonExecutable(string path)
    {
        if (!IsPosix())
        {
            throw new PlatformNotSupportedException(WindowsNotSupported);
        }

        File.SetUnixFileMode(path, File.GetUnixFileMode(path) & ~ExecuteBits);
    }

    /// <inheritdoc/>
    public bool IsCaseSensitive(string path)
    {
        // Native-first (case-sensitivity-detected-per-filesystem): the OS variant answers directly where the OS has a
        // native query — on macOS through pathconf(path, _PC_CASE_SENSITIVE) — and reports failure otherwise. The native
        // query is OS-divergent, so it lives in the variant each POSIX per-OS assembly implements, keeping this shared
        // source free of any single-OS branch (DN0037). Whenever no native query answers — Linux always, and macOS when
        // pathconf cannot answer — the shared read-only probe is the fallback, and the probe's own documented
        // case-sensitive default is the last resort.
        if (_variant.TryQueryCaseSensitivity(path, out bool caseSensitive))
        {
            return caseSensitive;
        }

        return _shared.ProbeCaseSensitive(path);
    }

    /// <inheritdoc />
    public CodeSignatureCheck CheckCodeSignature(string path, IReadOnlyCollection<string> pinnedSignerSha256)
    {
        // Validated here once for both OSes, so a malformed pin fails on every OS alike; the variant then checks the
        // OS's own signature (Linux has none).
        ArgumentException.ThrowIfNullOrEmpty(path);
        CodeSignatureVerdict.RequireWellFormed(pinnedSignerSha256);
        return _variant.CheckCodeSignature(path, pinnedSignerSha256);
    }

    /// <inheritdoc/>
    public IDisposable? TryLockExclusive(string lockPath)
    {
        _shared.CreateFileIfMissing(lockPath);

        // open(2) without O_CREAT takes no mode argument, so the variadic call is made with its fixed arguments only.
        SafeFileHandle handle = Open(lockPath, OpenReadWrite | _variant.OpenCloseOnExec);
        if (handle.IsInvalid)
        {
            int openError = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw new IOException($"Cannot open the lock file '{lockPath}' (errno {openError}).");
        }

        if (Flock(handle, LockExclusive | LockNonBlocking) == 0)
        {
            return handle;
        }

        int error = Marshal.GetLastPInvokeError();
        handle.Dispose();
        return error == _variant.WouldBlockErrno ? null : throw new IOException($"Cannot lock '{lockPath}' (errno {error}).");
    }

    /// <summary>
    /// Creates the POSIX file system, wired to the shared OS-uniform helper it routes its uniform calls through, the
    /// wrapper factory the shared base reads the OS-uniform symlink target through, and the variant of the OS it runs on.
    /// </summary>
    /// <param name="shared">The shared OS-uniform file operations, built once by the platform factory.</param>
    /// <param name="factory">The wrapper factory the symlink-target read obtains <c>*Info</c> views through.</param>
    /// <param name="variant">What differs on this OS (macOS or Linux).</param>
    /// <returns>The file system, as its interface.</returns>
    internal static IPlatformFileSystem Create(PlatformFileSystemShared shared, IFileInfoFactory factory, IPosixVariant variant) =>
        new PosixFileSystem(shared, factory, variant);

    // The single Windows guard for the three POSIX-only executable-bit methods. [UnsupportedOSPlatformGuard("windows")]
    // states that a true result guarantees the code is not on Windows, so the File.Get/SetUnixFileMode calls each
    // method reaches after this guard passes are proven safe to CA1416 without a suppression.
    [UnsupportedOSPlatformGuard("windows")]
    private static bool IsPosix() => !OperatingSystem.IsWindows();

    // rename(2): atomically replaces an existing symlink with another — how a version pointer is flipped without a window
    // where it is absent. The managed File.Move/Directory.Move APIs do not replace a directory symlink atomically. The
    // same libc rename serves macOS and Linux. Zero on success; non-zero with errno set on failure.
    [LibraryImport("libc", EntryPoint = "rename", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int Rename(string oldPath, string newPath);

    // open(2) without O_CREAT, so with no mode argument. The descriptor is closed when disposed; invalid with errno set
    // on failure.
    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial SafeFileHandle Open(string path, int flags);

    // flock(2): applies or removes an advisory lock on an open file, the lock Rust's File::lock takes. Zero on success,
    // minus one with errno set on failure.
    [LibraryImport("libc", EntryPoint = "flock", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int Flock(SafeFileHandle handle, int operation);

    private void TryRemoveLink(string linkPath)
    {
        try
        {
            _shared.DeleteFile(linkPath);
        }
        catch (IOException)
        {
            // Best-effort cleanup of a stray temporary symlink.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of a stray temporary symlink.
        }
    }
}
