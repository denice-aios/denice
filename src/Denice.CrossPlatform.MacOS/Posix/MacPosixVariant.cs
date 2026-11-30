// Copyright (c) Denice.ai. All rights reserved.

using System.IO;
using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Posix;

namespace Denice.CrossPlatform.MacOS.Posix;

/// <summary>
/// The macOS half of the shared POSIX file system (core-layering design, step 13): the per-user data folder
/// (<c>~/Library/Application Support/Denice/</c>), the native case-sensitivity query through <c>pathconf</c>, the macOS
/// open/errno constants, and the Apple code-signature check (in <c>MacPosixVariant.CodeSignature.cs</c>). It compiles
/// only into the macOS assembly, so the Linux build never carries the macOS <c>pathconf</c> query or the Security
/// framework check as dead, uncoverable code. Because it runs only on macOS, it needs no OS branch.
/// </summary>
internal sealed partial class MacPosixVariant : IPosixVariant
{
    // The macOS pathconf name _PC_CASE_SENSITIVE, verified against the SDK header
    // (/Library/Developer/CommandLineTools/SDKs/MacOSX.sdk/usr/include/sys/unistd.h: "#define _PC_CASE_SENSITIVE 11").
    // It is a macOS-specific constant; Linux has no such query, which is why this const and its P/Invoke live here.
    private const int PosixCaseSensitiveName = 11;

    // Private constructor: the macOS PlatformServices.Create() builds the one variant through Create().
    private MacPosixVariant()
    {
    }

    /// <inheritdoc />
    // macOS keeps per-user application data under ~/Library/Application Support (the owner's choice for Denice's
    // settings folder), so the base is the home directory.
    public UserDataFolder UserDataFolder { get; } =
        new(EnvironmentVariable: null, RelativePath: Path.Combine("Library", "Application Support", "Denice"));

    /// <inheritdoc />
    // open(2) O_CLOEXEC on macOS (sys/fcntl.h: 0x01000000).
    public int OpenCloseOnExec => 0x01000000;

    /// <inheritdoc />
    // errno EWOULDBLOCK on macOS (sys/errno.h: 35).
    public int WouldBlockErrno => 35;

    /// <inheritdoc />
    // macOS answers directly with pathconf(path, _PC_CASE_SENSITIVE): 1 (case-sensitive) or 0 (not). When pathconf
    // cannot answer (returns -1) this reports failure so the shared read-only probe takes over.
    public bool TryQueryCaseSensitivity(string path, out bool caseSensitive)
    {
        long native = PathConf(path, PosixCaseSensitiveName);
        if (native >= 0)
        {
            caseSensitive = native == 1;
            return true;
        }

        caseSensitive = false;
        return false;
    }

    /// <summary>Creates the macOS variant of the POSIX file system.</summary>
    /// <returns>The variant.</returns>
    internal static IPosixVariant Create() => new MacPosixVariant();

    // pathconf(2): with name _PC_CASE_SENSITIVE (11 on macOS) it answers whether the file system backing the path is
    // case-sensitive. The libc signature is long pathconf(const char *path, int name); long is 64-bit on the LP64 macOS
    // ABI, marshalled as long. It returns 1 (case-sensitive) or 0 (not), or -1 with errno set when the query is
    // unavailable or the name is unsupported.
    [LibraryImport("libc", EntryPoint = "pathconf", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial long PathConf(string path, int name);
}
