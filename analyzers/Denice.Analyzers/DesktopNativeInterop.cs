// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// The former named per-OS desktop allowances. Every one has moved to its owner in the native owner table
/// (<see cref="NativeOwners"/>, core-layering design steps 10–11), and <see cref="NativeOwnerRollout"/> enforces the table in
/// every assembly, so no allowance is left: a native use outside the filesystem owner is reported. Only DN0101's
/// pre-table path still calls this, for an assembly whose switch would be off. Step 12 deletes this class with that path.
/// </summary>
internal static class DesktopNativeInterop
{
    /// <summary>Determines whether a native use belongs to a named per-OS desktop allowance; none is left.</summary>
    /// <param name="context">The operation context.</param>
    /// <param name="member">The invoked native member.</param>
    /// <param name="type">The native member's declaring type.</param>
    /// <returns>Always <see langword="false"/>.</returns>
    internal static bool IsAllowed(OperationAnalysisContext context, ISymbol member, INamedTypeSymbol type) => false;
}
