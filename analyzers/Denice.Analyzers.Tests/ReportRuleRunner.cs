// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// The one runner for the report-only (Info) rules that read production assemblies only (DN0113 and the reports after
/// it): the binary categories file names the assembly production, or test when its name ends in <c>.Tests</c>; no
/// analyzer may crash (AD0001); every result of the rule must be reported at Info. Returns the rule's messages, sorted.
/// </summary>
internal static class ReportRuleRunner
{
    /// <summary>Compiles <paramref name="source"/> as <paramref name="assemblyName"/>, unsafe code allowed, and runs
    /// <paramref name="analyzer"/> on it.</summary>
    /// <param name="analyzer">The rule.</param>
    /// <param name="diagnosticId">The rule's id.</param>
    /// <param name="source">The source.</param>
    /// <param name="assemblyName">The assembly's name.</param>
    /// <returns>The rule's messages, sorted.</returns>
    internal static async Task<string[]> RunAsync(DiagnosticAnalyzer analyzer, string diagnosticId, string source, string assemblyName) =>
        await RunAsync(analyzer, diagnosticId, await DisposeOwnedObjectsRunner.CompileAsync(source, assemblyName, allowUnsafe: true).ConfigureAwait(false))
            .ConfigureAwait(false);

    /// <summary>Runs <paramref name="analyzer"/> on a compilation, which the binary categories file names by its assembly name.</summary>
    /// <param name="analyzer">The rule.</param>
    /// <param name="diagnosticId">The rule's id.</param>
    /// <param name="compilation">The compilation.</param>
    /// <returns>The rule's messages, sorted.</returns>
    internal static async Task<string[]> RunAsync(DiagnosticAnalyzer analyzer, string diagnosticId, Compilation compilation)
    {
        string assemblyName = compilation.AssemblyName ?? string.Empty;
        string yaml = string.Join(
            "\n",
            "binaries:",
            "  - name: " + assemblyName,
            "    type: " + (assemblyName.EndsWith(".Tests", StringComparison.Ordinal) ? "test" : "production"),
            "    language: dotnet",
            "    references: []",
            "    internalsVisibleTo: []");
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
