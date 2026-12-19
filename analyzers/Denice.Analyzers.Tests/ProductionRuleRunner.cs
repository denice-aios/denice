// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// The one runner for the report-only rules that read production assemblies only (DN0113, DN0117): it compiles a fixture
/// with unsafe code allowed, hands the rule a binary categories file naming the assembly (a test assembly when its name
/// ends in <c>.Tests</c>, production otherwise), and returns only that rule's Info reports, each as its message, sorted.
/// PR #299 (native owners report) adds ReportRuleRunner, the same runner with the rule's id given: when both land they
/// become one, and the DN0113 and DN0119 tests use it.
/// </summary>
internal static class ProductionRuleRunner
{
    /// <summary>Runs one rule over a fixture compiled as the named assembly.</summary>
    /// <param name="analyzer">The rule's analyzer.</param>
    /// <param name="source">The fixture.</param>
    /// <param name="assemblyName">The assembly name, which the binary categories file lists.</param>
    /// <returns>The rule's messages, sorted.</returns>
    internal static async Task<string[]> MessagesAsync(DiagnosticAnalyzer analyzer, string source, string assemblyName)
    {
        string id = analyzer.SupportedDiagnostics[0].Id;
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
        Diagnostic[] ours = diagnostics.Where(diagnostic => string.Equals(diagnostic.Id, id, StringComparison.Ordinal)).ToArray();
        foreach (Diagnostic diagnostic in ours)
        {
            diagnostic.AssertReported(id, DiagnosticSeverity.Info);
        }

        return ours.Select(diagnostic => diagnostic.Message()).OrderBy(message => message, StringComparer.Ordinal).ToArray();
    }
}
