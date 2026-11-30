// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;

namespace Denice.Analyzers;

/// <summary>The Linux rows of the native owner table.</summary>
internal static partial class NativeOwners
{
    // No Linux owner has landed yet: Denice.CrossPlatform.Linux and its .Hardware assembly are not enforced
    // (NativeOwnerRollout), so they keep DesktopNativeInterop until their owners arrive with their rows here.
    private static ImmutableArray<NativeOwnerEntry> LinuxEntries() => ImmutableArray<NativeOwnerEntry>.Empty;
}
