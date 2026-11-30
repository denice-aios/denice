// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;

namespace Denice.Analyzers;

/// <summary>The shared POSIX rows of the native owner table (core-layering design, step 13).</summary>
internal static partial class NativeOwners
{
    /// <summary>The C library as the POSIX file-system imports name it (the loader's own search, not a versioned file).</summary>
    internal const string PosixLibC = "libc";

    // libc file calls (design §2: "Security; libc file calls | IPlatformFileSystem"): the shared PosixFileSystem in
    // Denice.CrossPlatform.Posix owns the rename/open/flock family it declares as its own private LibraryImports. The
    // Posix assembly is enforced from the start (it is not in NativeOwnerRollout), so every native use there must
    // resolve to this row.
    private static ImmutableArray<NativeOwnerEntry> PosixEntries() => ImmutableArray.Create(
        NativeOwnerEntry.Family(
            PosixLibC,
            OwnerRow.Of(
                ContractInterfaces.PlatformFileSystem[0].Namespace,
                ContractInterfaces.PlatformFileSystem[0].Name,
                OwnerClass.InAssembly(CrossPlatformBoundary.PosixName)),
            "rename",
            "open",
            "flock"));
}
