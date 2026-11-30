// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;

namespace Denice.Analyzers;

/// <summary>The Windows rows of the native owner table.</summary>
internal static partial class NativeOwners
{
    // No Windows owner has landed yet: Denice.CrossPlatform.Windows and its .Hardware assembly are not enforced
    // (NativeOwnerRollout), so they keep DesktopNativeInterop until their owners arrive with their rows here.
    private static ImmutableArray<NativeOwnerEntry> WindowsEntries() => ImmutableArray<NativeOwnerEntry>.Empty;
}
