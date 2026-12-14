// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// Runs DN0109 and the real CA2000 over the same source, so the DN0109 tests can compare what each reports. The source
/// is compiled with the real <c>[Owned]</c> and <c>[Borrowed]</c> attributes from <c>src/Denice.Abstractions/Ownership</c>
/// and must compile cleanly. CA2000 comes from the Microsoft.CodeAnalysis.NetAnalyzers package the pinned SDK ships,
/// copied beside the tests and loaded as an analyzer file. Options are handed to both analyzers as
/// <c>.editorconfig</c> entries (<c>dotnet_code_quality.&lt;name&gt; = &lt;value&gt;</c>).
/// </summary>
internal static class DisposeOwnedObjectsRunner
{
    private const string Ca2000Id = "CA2000";

    private static readonly Lazy<DiagnosticAnalyzer> Ca2000 = new(LoadCa2000, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// Compiles <paramref name="source"/> with the ownership attributes, failing the test on any compiler error.
    /// </summary>
    /// <param name="source">The C# source.</param>
    /// <returns>The compilation.</returns>
    internal static async Task<Compilation> CompileAsync(string source)
    {
        ImmutableArray<MetadataReference> references = await ReferenceAssemblies.Net.Net90
            .ResolveAsync(LanguageNames.CSharp, CancellationToken.None)
            .ConfigureAwait(false);
        string ownership = Path.Combine(RepositoryFiles.FindRepositoryRoot(), "src", "Denice.Abstractions", "Ownership");
        IEnumerable<SyntaxTree> attributes = Directory.GetFiles(ownership, "*.cs")
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), path: path));
        CSharpCompilation compilation = CSharpCompilation.Create(
            "OwnershipUnderTest",
            new[] { CSharpSyntaxTree.ParseText(source), CSharpSyntaxTree.ParseText("global using System;") }.Concat(attributes),
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Disable)
                .WithSpecificDiagnosticOptions(ImmutableDictionary<string, ReportDiagnostic>.Empty
                    .Add(Ca2000Id, ReportDiagnostic.Warn)
                    .Add(DisposeOwnedObjectsAnalyzer.DiagnosticId, ReportDiagnostic.Warn)));

        Assert.Empty(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        return compilation;
    }

    /// <summary>Runs DN0109 over the source and returns what it reports.</summary>
    /// <param name="source">The C# source.</param>
    /// <param name="options">The options, as <c>name=value</c> pairs separated by <c>;</c>.</param>
    /// <returns>The diagnostics.</returns>
    internal static async Task<ImmutableArray<Diagnostic>> RunDn0109Async(string source, string options = "") =>
        await RunAsync(new DisposeOwnedObjectsAnalyzer(), await CompileAsync(source).ConfigureAwait(false), options).ConfigureAwait(false);

    /// <summary>Runs CA2000 and DN0109 over the source and returns each one's reports, in the form <see cref="Key"/> gives.</summary>
    /// <param name="source">The C# source.</param>
    /// <param name="options">The options, as <c>name=value</c> pairs separated by <c>;</c>.</param>
    /// <returns>CA2000's reports and DN0109's reports.</returns>
    internal static async Task<(IReadOnlyList<string> Ca2000, IReadOnlyList<string> Dn0109)> CompareAsync(string source, string options = "")
    {
        Compilation compilation = await CompileAsync(source).ConfigureAwait(false);
        ImmutableArray<Diagnostic> ca2000 = await RunAsync(Ca2000.Value, compilation, options).ConfigureAwait(false);
        ImmutableArray<Diagnostic> dn0109 = await RunAsync(new DisposeOwnedObjectsAnalyzer(), compilation, options).ConfigureAwait(false);
        return (Keys(ca2000, Ca2000Id), Keys(dn0109, DisposeOwnedObjectsAnalyzer.DiagnosticId));
    }

    /// <summary>
    /// The form a report is compared in: its line and column (zero-based) and its message, which carries the
    /// "not disposed" or "may be disposed" wording and the exception-path wording.
    /// </summary>
    /// <param name="diagnostic">The report.</param>
    /// <returns>The key.</returns>
    internal static string Key(Diagnostic diagnostic)
    {
        Microsoft.CodeAnalysis.Text.LinePosition start = diagnostic.Location.GetLineSpan().StartLinePosition;
        return string.Create(CultureInfo.InvariantCulture, $"{start.Line},{start.Character}: {diagnostic.GetMessage(CultureInfo.InvariantCulture)}");
    }

    private static string[] Keys(ImmutableArray<Diagnostic> diagnostics, string id)
    {
        Assert.DoesNotContain(diagnostics, diagnostic => string.Equals(diagnostic.Id, "AD0001", StringComparison.Ordinal));
        return diagnostics.Where(diagnostic => string.Equals(diagnostic.Id, id, StringComparison.Ordinal)).Select(Key).OrderBy(key => key, StringComparer.Ordinal).ToArray();
    }

    private static async Task<ImmutableArray<Diagnostic>> RunAsync(DiagnosticAnalyzer analyzer, Compilation compilation, string options)
    {
        var analyzerOptions = new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty, new OptionsProvider(options));
        CompilationWithAnalyzers withAnalyzers = compilation.WithAnalyzers(
            ImmutableArray.Create(analyzer),
            new CompilationWithAnalyzersOptions(analyzerOptions, onAnalyzerException: null, concurrentAnalysis: false, logAnalyzerExecutionTime: false));
        return await withAnalyzers.GetAnalyzerDiagnosticsAsync().ConfigureAwait(false);
    }

    private static DiagnosticAnalyzer LoadCa2000()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "ca2000", "Microsoft.CodeAnalysis.NetAnalyzers.dll");
        return new AnalyzerFileReference(path, new Loader())
            .GetAnalyzers(LanguageNames.CSharp)
            .Single(analyzer => analyzer.SupportedDiagnostics.Any(descriptor => string.Equals(descriptor.Id, Ca2000Id, StringComparison.Ordinal)));
    }

    /// <summary>Loads the analyzer assembly from its file.</summary>
    private sealed class Loader : IAnalyzerAssemblyLoader
    {
        /// <inheritdoc />
        public void AddDependencyLocation(string fullPath)
        {
        }

        /// <inheritdoc />
        public Assembly LoadFromPath(string fullPath) => AssemblyLoadContext.Default.LoadFromAssemblyPath(fullPath);
    }

    /// <summary>Hands every tree the same <c>.editorconfig</c> options.</summary>
    private sealed class OptionsProvider : AnalyzerConfigOptionsProvider
    {
        private readonly AnalyzerConfigOptions _options;

        public OptionsProvider(string options) => _options = new Options(options);

        /// <inheritdoc />
        public override AnalyzerConfigOptions GlobalOptions => _options;

        /// <inheritdoc />
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => _options;

        /// <inheritdoc />
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => _options;
    }

    /// <summary>The <c>dotnet_code_quality.&lt;name&gt;</c> entries of one options string.</summary>
    private sealed class Options : AnalyzerConfigOptions
    {
        private readonly Dictionary<string, string> _entries = new(StringComparer.Ordinal);

        public Options(string options)
        {
            foreach (string[] pair in options.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(entry => entry.Split('=')))
            {
                _entries["dotnet_code_quality." + pair[0]] = pair[1];
            }
        }

        /// <inheritdoc />
        public override bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value) =>
            _entries.TryGetValue(key, out value);
    }
}
