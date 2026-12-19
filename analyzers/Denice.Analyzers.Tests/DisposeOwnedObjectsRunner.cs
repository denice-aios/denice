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
/// Runs DN0109 and the real CA2000, or DN0110 and the real CA2213 and CA1001, over the same source, so the DN0109 and
/// DN0110 tests can compare what each reports. The source
/// is compiled with the real <c>[Owned]</c> and <c>[Borrowed]</c> attributes from <c>src/Denice.Abstractions/Ownership</c>
/// and must compile cleanly. The CA rules come from the Microsoft.CodeAnalysis.NetAnalyzers package the pinned SDK ships,
/// copied beside the tests and loaded as an analyzer file. Options are handed to both analyzers as
/// <c>.editorconfig</c> entries (<c>dotnet_code_quality.&lt;name&gt; = &lt;value&gt;</c>).
/// </summary>
internal static class DisposeOwnedObjectsRunner
{
    private static readonly string[] Ca2000 = { "CA2000" };

    private static readonly string[] Ca2213AndCa1001 = { "CA2213", "CA1001" };

    private static readonly Lazy<ImmutableArray<DiagnosticAnalyzer>> NetAnalyzers = new(LoadNetAnalyzers, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// Compiles <paramref name="source"/> with the ownership attributes, failing the test on any compiler error.
    /// </summary>
    /// <param name="source">The C# source.</param>
    /// <param name="assemblyName">The assembly name, for a rule that turns on it.</param>
    /// <param name="allowUnsafe">Whether unsafe code (pointers) is allowed, as <c>AllowUnsafeBlocks</c> does.</param>
    /// <param name="referenced">Other compilations the source references (another assembly of the product), or none.</param>
    /// <returns>The compilation.</returns>
    internal static async Task<Compilation> CompileAsync(
        string source, string assemblyName = "OwnershipUnderTest", bool allowUnsafe = false, IEnumerable<Compilation>? referenced = null)
    {
        ImmutableArray<MetadataReference> references = (await ReferenceAssemblies.Net.Net90
            .ResolveAsync(LanguageNames.CSharp, CancellationToken.None)
            .ConfigureAwait(false))
            .AddRange((referenced ?? Enumerable.Empty<Compilation>()).Select(compilation => compilation.ToMetadataReference()));
        string ownership = Path.Combine(RepositoryFiles.FindRepositoryRoot(), "src", "Denice.Abstractions", "Ownership");
        IEnumerable<SyntaxTree> attributes = Directory.GetFiles(ownership, "*.cs")
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), path: path));
        CSharpCompilation compilation = CSharpCompilation.Create(
            assemblyName,
            new[] { CSharpSyntaxTree.ParseText(source), CSharpSyntaxTree.ParseText("global using System;") }.Concat(attributes),
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Disable, allowUnsafe: allowUnsafe)
                .WithSpecificDiagnosticOptions(Ca2000.Concat(Ca2213AndCa1001)
                    .Append(DisposeOwnedObjectsAnalyzer.DiagnosticId)
                    .Append(DisposeOwnedFieldsAnalyzer.DiagnosticId)
                    .ToImmutableDictionary(id => id, _ => ReportDiagnostic.Warn)));

        Assert.Empty(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        return compilation;
    }

    /// <summary>Runs one of our analyzers over the source and returns what it reports.</summary>
    /// <param name="analyzer">The analyzer.</param>
    /// <param name="source">The C# source.</param>
    /// <returns>The diagnostics.</returns>
    internal static async Task<ImmutableArray<Diagnostic>> RunAsync(DiagnosticAnalyzer analyzer, string source) =>
        await RunAsync(ImmutableArray.Create(analyzer), await CompileAsync(source).ConfigureAwait(false), string.Empty).ConfigureAwait(false);

    /// <summary>Runs one of our analyzers over a compilation with the given additional files and returns what it reports.</summary>
    /// <param name="analyzer">The analyzer.</param>
    /// <param name="compilation">The compilation, from <see cref="CompileAsync"/>.</param>
    /// <param name="additionalFiles">The additional files, as a build hands a project's AdditionalFiles items.</param>
    /// <returns>The diagnostics.</returns>
    internal static Task<ImmutableArray<Diagnostic>> RunAsync(DiagnosticAnalyzer analyzer, Compilation compilation, ImmutableArray<AdditionalText> additionalFiles) =>
        RunAsync(ImmutableArray.Create(analyzer), compilation, string.Empty, additionalFiles);

    /// <summary>Runs CA2000 and DN0109 over the source and returns each one's reports, in the form <see cref="Key"/> gives.</summary>
    /// <param name="source">The C# source.</param>
    /// <param name="options">The options, as <c>name=value</c> pairs separated by <c>;</c>.</param>
    /// <returns>CA2000's reports and DN0109's reports.</returns>
    internal static Task<(IReadOnlyList<string> Theirs, IReadOnlyList<string> Ours)> CompareAsync(string source, string options = "") =>
        CompareAsync(new DisposeOwnedObjectsAnalyzer(), DisposeOwnedObjectsAnalyzer.DiagnosticId, Ca2000, source, options);

    /// <summary>Runs CA2213 and CA1001, and DN0110, over the source and returns their reports, in the form <see cref="Key"/> gives.</summary>
    /// <param name="source">The C# source.</param>
    /// <param name="options">The options, as <c>name=value</c> pairs separated by <c>;</c>.</param>
    /// <returns>CA2213's and CA1001's reports, and DN0110's reports.</returns>
    internal static Task<(IReadOnlyList<string> Theirs, IReadOnlyList<string> Ours)> CompareFieldsAsync(string source, string options = "") =>
        CompareAsync(new DisposeOwnedFieldsAnalyzer(), DisposeOwnedFieldsAnalyzer.DiagnosticId, Ca2213AndCa1001, source, options);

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

    private static async Task<(IReadOnlyList<string> Theirs, IReadOnlyList<string> Ours)> CompareAsync(
        DiagnosticAnalyzer ours, string ourId, string[] theirIds, string source, string options)
    {
        Compilation compilation = await CompileAsync(source).ConfigureAwait(false);
        ImmutableArray<DiagnosticAnalyzer> theirs = NetAnalyzers.Value
            .Where(analyzer => analyzer.SupportedDiagnostics.Any(descriptor => theirIds.Contains(descriptor.Id, StringComparer.Ordinal)))
            .ToImmutableArray();
        ImmutableArray<Diagnostic> theirReports = await RunAsync(theirs, compilation, options).ConfigureAwait(false);
        ImmutableArray<Diagnostic> ourReports = await RunAsync(ImmutableArray.Create(ours), compilation, options).ConfigureAwait(false);
        return (Keys(theirReports, theirIds), Keys(ourReports, new[] { ourId }));
    }

    private static string[] Keys(ImmutableArray<Diagnostic> diagnostics, string[] ids)
    {
        Assert.DoesNotContain(diagnostics, diagnostic => string.Equals(diagnostic.Id, "AD0001", StringComparison.Ordinal));
        return diagnostics.Where(diagnostic => ids.Contains(diagnostic.Id, StringComparer.Ordinal)).Select(Key).OrderBy(key => key, StringComparer.Ordinal).ToArray();
    }

    private static async Task<ImmutableArray<Diagnostic>> RunAsync(
        ImmutableArray<DiagnosticAnalyzer> analyzers, Compilation compilation, string options, ImmutableArray<AdditionalText> additionalFiles = default)
    {
        var analyzerOptions = new AnalyzerOptions(additionalFiles.IsDefault ? ImmutableArray<AdditionalText>.Empty : additionalFiles, new OptionsProvider(options));
        CompilationWithAnalyzers withAnalyzers = compilation.WithAnalyzers(
            analyzers,
            new CompilationWithAnalyzersOptions(analyzerOptions, onAnalyzerException: null, concurrentAnalysis: false, logAnalyzerExecutionTime: false));
        return await withAnalyzers.GetAnalyzerDiagnosticsAsync().ConfigureAwait(false);
    }

    private static ImmutableArray<DiagnosticAnalyzer> LoadNetAnalyzers()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "ca2000", "Microsoft.CodeAnalysis.NetAnalyzers.dll");
        return new AnalyzerFileReference(path, new Loader()).GetAnalyzers(LanguageNames.CSharp);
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
