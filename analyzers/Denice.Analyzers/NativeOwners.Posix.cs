// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;

namespace Denice.Analyzers;

/// <summary>The shared POSIX rows of the native owner table (core-layering design, step 13).</summary>
internal static partial class NativeOwners
{
    /// <summary>The C library as the POSIX file-system imports name it (the loader's own search, not a versioned file).</summary>
    internal const string PosixLibC = "libc";

    // libc file calls (design §2: "Security; libc file calls | IPlatformFileSystem"): the shared PosixFileSystem in
    // Denice.CrossPlatform.Posix makes them through their owner, ILibcFiles in Denice.CrossPlatform.Posix.Native (no native
    // code outside a *.Native assembly), the one class that declares and calls libc's rename, open and flock.
    private static ImmutableArray<NativeOwnerEntry> PosixEntries() => ImmutableArray.Create(
        NativeOwnerEntry.Family(
            PosixLibC,
            OwnerRow.Of(CrossPlatformBoundary.PosixNativeName, "ILibcFiles", OwnerClass.InAssembly(CrossPlatformBoundary.PosixNativeName)),
            "rename",
            "open",
            "flock"));
}
