// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.IO;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Native;
using Denice.CrossPlatform.Posix;
using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Linux.Posix;

/// <summary>
/// The Linux half of the shared POSIX file system (core-layering design, step 13): the per-user data folder
/// (<c>~/.config/denice/</c>), the Linux open/errno constants, and the exclusive recording-file creation the recorder
/// uses, whose libc calls are the native assembly's <see cref="ILibcFileCalls"/>. Linux has no <c>pathconf</c> case-sensitivity name, so there is no native query — it defers to the shared
/// read-only probe — and no operating-system code signature, so every check reports
/// <see cref="CodeSignatureStatus.NotApplicable"/> (the cosign bundle covers Linux). This is genuinely Linux-specific
/// behavior, not a copy of the macOS variant; it compiles only into the Linux assembly.
/// </summary>
internal sealed class LinuxPosixVariant : IPosixVariant
{
    // open(2) O_CLOEXEC on Linux (asm-generic/fcntl.h: 02000000 octal).
    private const int CloseOnExec = 0x80000;

    /// <summary>
    /// Initializes a new instance of the <see cref="LinuxPosixVariant"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal LinuxPosixVariant()
    {
    }

    /// <inheritdoc />
    // The owner's choice for Linux is exactly ~/.config/denice/ (the base is the home directory); XDG_CONFIG_HOME is
    // deliberately not consulted.
    public UserDataFolder UserDataFolder { get; } =
        new(EnvironmentVariable: null, RelativePath: Path.Combine(".config", "denice"));

    /// <inheritdoc />
    public int OpenCloseOnExec => CloseOnExec;

    /// <inheritdoc />
    // errno EWOULDBLOCK on Linux (asm-generic/errno-base.h: EAGAIN 11).
    public int WouldBlockErrno => 11;

    /// <inheritdoc />
    public CodeSignatureFormat CodeSignatureFormat => CodeSignatureFormat.None;

    /// <inheritdoc />
    // Linux has no native case-sensitivity query (the macOS _PC_CASE_SENSITIVE pathconf name has no Linux meaning), so
    // this reports failure and the shared PosixFileSystem falls back to the OS-uniform read-only probe.
    public bool TryQueryCaseSensitivity(string path, out bool caseSensitive)
    {
        caseSensitive = false;
        return false;
    }

    /// <inheritdoc />
    public CodeSignatureCheck CheckCodeSignature(string path, IReadOnlyCollection<string> pinnedSignerSha256) =>
        new(
            CodeSignatureStatus.NotApplicable,
            null,
            $"Linux has no operating-system code signature; '{path}' was not checked.");

    /// <summary>Exclusively creates a seekable regular recording file without replacing an existing entry.</summary>
    /// <param name="path">The new output path.</param>
    /// <returns>The owned descriptor, retained until the media pipeline releases it.</returns>
    internal static SafeFileHandle CreateRecordingFile(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        const int readWrite = 2;
        const int create = 0x40;
        const int exclusive = 0x80;

        // O_CREAT | O_EXCL creates a regular file and rejects existing entries,
        // including final-component symbolic links. No check-then-open race.
        // openat(2) relative to the working directory with an explicit creation mode (filtered by the process umask):
        // open(2)'s exact behavior for this path. libc open is the shared PosixFileSystem's, which takes no mode.
        ILibcFileCalls calls = ServiceLookup.Get<ILibcFileCalls>();
        SafeFileHandle handle = calls.OpenRelative(path, readWrite | create | exclusive | CloseOnExec, 0x1B6, out int openError);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            throw new IOException($"Cannot exclusively create recording '{path}' (errno {openError}).");
        }

        try
        {
            // Validate the opened descriptor itself, not its pathname. mp4mux
            // needs a seekable destination to rewrite its final headers.
            if (calls.Seek(handle, 0, 0, out int error) != 0)
            {
                throw new IOException($"The recording destination is not seekable (errno {error}).");
            }

            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }
}
