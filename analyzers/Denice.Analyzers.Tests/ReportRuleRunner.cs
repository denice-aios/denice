// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// Runs one report-only (Info) rule over one assembly: the binary categories file names the assembly production, or test
/// when its name ends in <c>.Tests</c>; no analyzer may crash (AD0001); every result of the rule must be reported at Info.
/// Returns the rule's messages, sorted.
/// </summary>
internal static class ReportRuleRunner
{
    /// <summary>Compiles <paramref name="source"/> as <paramref name="assemblyName"/> and runs <paramref name="analyzer"/> on it.</summary>
    /// <param name="analyzer">The rule.</param>
    /// <param name="diagnosticId">The rule's id.</param>
    /// <param name="source">The source.</param>
    /// <param name="assemblyName">The assembly's name.</param>
    /// <returns>The rule's messages, sorted.</returns>
    internal static async Task<string[]> RunAsync(DiagnosticAnalyzer analyzer, string diagnosticId, string source, string assemblyName)
    {
        string yaml = string.Join(
            "\n",
            "binaries:",
            "  - name: " + assemblyName,
            "    type: " + (assemblyName.EndsWith(".Tests", StringComparison.Ordinal) ? "test" : "production"),
            "    language: dotnet",
            "    references: []",
            "    internalsVisibleTo: []");
        Compilation compilation = await DisposeOwnedObjectsRunner.CompileAsync(source, assemblyName, allowUnsafe: true).ConfigureAwait(false);
        ImmutableArray<Diagnostic> diagnostics = await DisposeOwnedObjectsRunner.RunAsync(
            analyzer,
            compilation,
            ImmutableArray.Create<AdditionalText>(new InMemoryText("/repo/eng/obj/" + BinaryCategories.FileName, yaml))).ConfigureAwait(false);
        Assert.DoesNotContain(diagnostics, diagnostic => string.Equals(diagnostic.Id, "AD0001", StringComparison.Ordinal));
        Diagnostic[] ours = diagnostics.Where(diagnostic => string.Equals(diagnostic.Id, diagnosticId, StringComparison.Ordinal)).ToArray();
        foreach (Diagnostic diagnostic in ours)
        {
            diagnostic.AssertReported(diagnosticId, DiagnosticSeverity.Info);
        }

        return ours.Select(diagnostic => diagnostic.Message()).OrderBy(message => message, StringComparer.Ordinal).ToArray();
    }
}
