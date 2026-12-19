// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// The checks every OS's production native owner rows share (step 4): DN0104's library list against the table, and the
/// production DN0101 rule run over a source.
/// </summary>
internal static class ProductionOwnerRows
{
    /// <summary>
    /// Asserts DN0104's library list for <paramref name="nativeAssembly"/> against the table: every GPU/media library of
    /// that OS has rows, and every row of it is gated to the OS's native assembly.
    /// </summary>
    /// <param name="nativeAssembly">The OS's native assembly, where its GPU/media native code lives.</param>
    internal static void AssertEveryDn0104LibraryIsOwnedOnlyBy(string nativeAssembly)
    {
        HardwareInteropProfile profile = HardwareInteropProfile.All.Single(candidate => string.Equals(candidate.HardwareAssembly, nativeAssembly, StringComparison.Ordinal));
        Compilation hardware = CSharpCompilation.Create(nativeAssembly);

        Assert.All(profile.Libraries, library =>
        {
            ImmutableArray<NativeOwnerEntry> rows = NativeOwners.Table.Entries.Where(entry => string.Equals(entry.Library, library, StringComparison.Ordinal)).ToImmutableArray();
            Assert.NotEmpty(rows);
            Assert.All(rows, entry => Assert.True(entry.Owner.Gate(hardware)));
        });
    }

    /// <summary>Runs the production DN0101 rule over <paramref name="source"/>, compiled with unsafe code allowed.</summary>
    /// <param name="source">The source.</param>
    /// <param name="assembly">The assembly to compile it into.</param>
    /// <returns>The diagnostics the rule reported.</returns>
    internal static Task<ImmutableArray<Diagnostic>> RunDn0101Async(string source, string assembly) =>
        AnalyzerRunner.RunAsync(new OsDivergentFilesystemOnlyInCrossPlatformAnalyzer(), source, assembly, allowUnsafe: true);

    /// <summary>Asserts that DN0101 reported exactly the import's declaration and its call.</summary>
    /// <param name="diagnostics">The diagnostics.</param>
    internal static void AssertDeclarationAndCallReported(ImmutableArray<Diagnostic> diagnostics)
    {
        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal(OsDivergentFilesystemOnlyInCrossPlatformAnalyzer.DiagnosticId, diagnostic.Id));
    }
}
