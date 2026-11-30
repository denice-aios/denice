// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Posix;

/// <summary>
/// What the shared <see cref="PosixFileSystem"/> needs from the operating system it runs on (core-layering design,
/// step 13): the parts of the POSIX file system that differ between macOS and Linux. Each POSIX per-OS assembly
/// implements it once (<c>MacPosixVariant</c>, <c>LinuxPosixVariant</c>), so each OS's native query or check compiles
/// only into that OS's build and never becomes dead code in the other. The variant is part of the file system's owner:
/// its native calls are allowed by DN0101 in the macOS and Linux assemblies only.
/// </summary>
internal interface IPosixVariant
{
    /// <summary>Gets the per-user data folder on this OS.</summary>
    UserDataFolder UserDataFolder { get; }

    /// <summary>Gets this kernel's <c>open(2)</c> <c>O_CLOEXEC</c> flag value.</summary>
    int OpenCloseOnExec { get; }

    /// <summary>Gets this kernel's <c>errno</c> value for a lock that would block (<c>EWOULDBLOCK</c>).</summary>
    int WouldBlockErrno { get; }

    /// <summary>Gets the kind of operating-system code signature this OS checks.</summary>
    CodeSignatureFormat CodeSignatureFormat { get; }

    /// <summary>
    /// Asks the OS directly whether the file system backing <paramref name="path"/> is case-sensitive.
    /// </summary>
    /// <param name="path">The path whose backing file system is queried.</param>
    /// <param name="caseSensitive">The answer, when the OS gave one.</param>
    /// <returns><see langword="true"/> when the OS answered; <see langword="false"/> when it has no native query or the
    /// query failed, so the shared read-only probe decides.</returns>
    bool TryQueryCaseSensitivity(string path, out bool caseSensitive);

    /// <summary>
    /// Checks the operating-system code signature of <paramref name="path"/> against the pinned signer fingerprints. The
    /// shared file system has already validated both arguments.
    /// </summary>
    /// <param name="path">The file or bundle to check.</param>
    /// <param name="pinnedSignerSha256">The well-formed pinned SHA-256 fingerprints of the accepted signers.</param>
    /// <returns>The check result.</returns>
    CodeSignatureCheck CheckCodeSignature(string path, IReadOnlyCollection<string> pinnedSignerSha256);
}
