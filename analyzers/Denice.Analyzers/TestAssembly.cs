// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// Identifies the test assemblies — those whose name ends in <c>.Tests</c> — and the one test-only assembly whose
/// types they alone may use, <c>Denice.TestHelpers</c>. The shipped executable must never be built against the fakes
/// the test helpers put on the service lookup, so a reference to a <c>Denice.TestHelpers</c> type from any assembly
/// that is not a test assembly is a build error (DN0018). This is the assembly-name gate for that rule, the same
/// shape as <see cref="CrossPlatformBoundary.IsCrossPlatformLibrary"/>.
/// </summary>
internal static class TestAssembly
{
    /// <summary>
    /// The assembly name of the test-only helpers assembly, referenced only by test projects and never shipped.
    /// The single owner of this value.
    /// </summary>
    internal const string TestHelpersName = "Denice.TestHelpers";

    /// <summary>The suffix every test assembly name ends in. The single owner of this value, shared with the native owner
    /// rollout, which names the per-OS spec test assembly from it.</summary>
    internal const string TestAssemblySuffix = ".Tests";

    /// <summary>
    /// Gets a value indicating whether <paramref name="compilation"/> is a test assembly — one whose name ends in
    /// <c>.Tests</c> — which is the only kind of assembly permitted to reference <c>Denice.TestHelpers</c>.
    /// </summary>
    /// <param name="compilation">The compilation under analysis.</param>
    /// <returns><see langword="true"/> when the assembly name ends in <c>.Tests</c>; otherwise
    /// <see langword="false"/>.</returns>
    internal static bool IsTestAssembly(Compilation compilation)
    {
        string? assemblyName = compilation.AssemblyName;
        return assemblyName is not null && assemblyName.EndsWith(TestAssemblySuffix, StringComparison.Ordinal);
    }

    /// <summary>
    /// Gets a value indicating whether <paramref name="compilation"/> is part of the test system — the
    /// <c>Denice.TestHelpers</c> assembly or any test project (name ending in <c>.Tests</c>). The single owner of
    /// the "TestHelpers OR .Tests" predicate: DN0025 skips these compilations (a fake and a proxy legitimately
    /// co-implement an owner interface there), DN0018's TestHelpers gate reuses it, and NoCoverageOptOutAnalyzer's
    /// coverage-scope-out check reuses it, so the disjunction is spelled in exactly one place.
    /// </summary>
    /// <param name="compilation">The compilation under analysis.</param>
    /// <returns><see langword="true"/> when the assembly is the test-only helpers or a test project.</returns>
    internal static bool IsTestSystemAssembly(Compilation compilation)
    {
        return string.Equals(compilation.AssemblyName, TestHelpersName, StringComparison.Ordinal)
            || IsTestAssembly(compilation);
    }

    /// <summary>
    /// Gets a value indicating whether <paramref name="symbol"/> is declared in the <c>Denice.TestHelpers</c>
    /// assembly — the test-only helpers whose types shipping code may not reference.
    /// </summary>
    /// <param name="symbol">The referenced symbol to test.</param>
    /// <returns><see langword="true"/> when the symbol comes from <c>Denice.TestHelpers</c>; otherwise
    /// <see langword="false"/>.</returns>
    internal static bool IsFromTestHelpers(ISymbol symbol)
    {
        return symbol.ContainingAssembly is not null
            && string.Equals(symbol.ContainingAssembly.Name, TestHelpersName, StringComparison.Ordinal);
    }
}
