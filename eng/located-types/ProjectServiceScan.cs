// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Denice.LocatedTypes;

/// <summary>
/// The services scan of one project, run by the build right after the project's own compile (eng/types.targets): it
/// rebuilds the compilation the compiler just made from the compiler's own inputs, given in a list file (the source files,
/// the files the source generators wrote, the reference assemblies with their aliases and packages, the implementation
/// assemblies the one definition of native reads private fields from, the preprocessor symbols, the
/// language version, nullable, unsafe, the output kind and the strong-name key, which internals grants are matched against),
/// and writes the project's <see cref="FactFile"/>. A project the binary categories file does not call production gets a
/// file saying so; a compilation with an error (it should have none, the compiler having just compiled it) gets a file
/// naming the first errors, and no traces.
/// </summary>
internal static class ProjectServiceScan
{
    /// <summary>
    /// Scans the project the list file describes and writes its facts file.
    /// </summary>
    /// <param name="listFile">The list file: one <c>key=value</c> per line.</param>
    /// <param name="output">The facts file to write.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>A task that completes when the file is written.</returns>
    internal static async Task RunAsync(string listFile, string output, CancellationToken cancellationToken)
    {
        ILookup<string, string> given = (await File.ReadAllLinesAsync(listFile, cancellationToken).ConfigureAwait(false))
            .Where(line => line.Contains('=', StringComparison.Ordinal))
            .ToLookup(line => line[..line.IndexOf('=', StringComparison.Ordinal)], line => line[(line.IndexOf('=', StringComparison.Ordinal) + 1)..], StringComparer.Ordinal);
        string One(string key) => given[key].FirstOrDefault() ?? string.Empty;

        string assembly = One("assembly");
        string[] sources = given["source"].Distinct(StringComparer.Ordinal).ToArray();
        (string, string)[] read = sources
            .Where(path => !ServiceScan.IsGenerated(path))
            .Select(path => (FactFile.RelativePath(path), FactFile.HashOf(path)))
            .ToArray();
        var traces = new ServiceTraces();
        string status = FactFile.NotProduction;
        BinaryCategories categories = BinaryCategories.Parse(File.Exists(One("categories")) ? await File.ReadAllTextAsync(One("categories"), cancellationToken).ConfigureAwait(false) : string.Empty);
        if (categories.CategoryOf(assembly) == BinaryCategory.Production)
        {
            CSharpCompilation compilation = Compilation(assembly, sources.Concat(given["generated"]), given, cancellationToken);
            Diagnostic[] errors = compilation.GetDiagnostics(cancellationToken).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
            status = errors.Length == 0 ? FactFile.Scanned : "errors: " + string.Join(" | ", errors.Take(3).Select(error => error.ToString()));
            if (errors.Length == 0)
            {
                Scan(compilation, Native(compilation, given), traces, cancellationToken);
            }
        }

        string text = new FactFile(assembly, One("rid"), status, read, traces).Text();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        await File.WriteAllTextAsync(output, text, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
    }

    private static void Scan(CSharpCompilation compilation, (NativeDefinition Definition, IReadOnlyDictionary<string, string> Packages) native, ServiceTraces traces, CancellationToken cancellationToken)
    {
        traces.Scanned.Add(compilation.AssemblyName!);
        ServiceScan.Read(compilation, native, traces, cancellationToken);
        foreach (SyntaxTree tree in compilation.SyntaxTrees.Where(tree => LocatedRegistrations.IsRegistrationFile(tree.FilePath)))
        {
            SemanticModel model = compilation.GetSemanticModel(tree);
            foreach (LocatedRegistration registration in LocatedRegistrations.In(tree, model, cancellationToken))
            {
                ServiceScan.Read(registration, ServiceScan.SiteOf(registration.Site), model, traces, cancellationToken);
            }
        }
    }

    // The compilation's one definition of native, reading each referenced assembly's private fields from its implementation
    // (the list's implementation= lines: the package runtime assemblies, then the referenced projects' own assemblies, the
    // first of a name winning), and the package each package reference came from (the third part of a reference= line; a
    // reference from a shared framework's targeting pack, which names its framework in the fourth part, is not a library).
    private static (NativeDefinition Definition, IReadOnlyDictionary<string, string> Packages) Native(CSharpCompilation compilation, ILookup<string, string> given)
    {
        var implementations = new Dictionary<string, MetadataReference>(StringComparer.Ordinal);
        foreach (string path in given["implementation"].Where(File.Exists))
        {
            implementations.TryAdd(System.Reflection.AssemblyName.GetAssemblyName(path).Name!, MetadataReference.CreateFromFile(path));
        }

        var packages = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string[] parts in given["reference"].Select(entry => entry.Split('|')).Where(parts => parts.Length > 2 && parts[2].Length > 0 && (parts.Length < 4 || parts[3].Length == 0) && File.Exists(parts[0])))
        {
            packages.TryAdd(System.Reflection.AssemblyName.GetAssemblyName(parts[0]).Name!, parts[2]);
        }

        return (NativeDefinition.Of(compilation, implementations), packages);
    }

    // The compilation the compiler made, from its inputs.
    private static CSharpCompilation Compilation(string assembly, IEnumerable<string> files, ILookup<string, string> given, CancellationToken cancellationToken)
    {
        string One(string key) => given[key].FirstOrDefault() ?? string.Empty;
        bool Yes(string key) => string.Equals(One(key), "true", StringComparison.OrdinalIgnoreCase);

        _ = LanguageVersionFacts.TryParse(One("langversion"), out LanguageVersion version);
        var parse = new CSharpParseOptions(
            version,
            preprocessorSymbols: One("defines").Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        SyntaxTree[] trees = files.Distinct(StringComparer.Ordinal)
            .Select(path =>
            {
                using FileStream stream = File.OpenRead(path);
                return CSharpSyntaxTree.ParseText(SourceText.From(stream), parse, path, cancellationToken);
            })
            .ToArray();
        MetadataReference[] references = given["reference"]
            .Select(entry => entry.Split('|'))
            .Select(parts => MetadataReference.CreateFromFile(
                parts[0],
                MetadataReferenceProperties.Assembly.WithAliases(parts.Length > 1 && parts[1].Length > 0 ? parts[1].Split(',', StringSplitOptions.TrimEntries).ToImmutableArray() : [])))
            .ToArray();
        OutputKind kind = One("outputtype").ToUpperInvariant() switch
        {
            "EXE" => OutputKind.ConsoleApplication,
            "WINEXE" => OutputKind.WindowsApplication,
            _ => OutputKind.DynamicallyLinkedLibrary,
        };
        NullableContextOptions nullable = One("nullable").ToUpperInvariant() switch
        {
            "ENABLE" => NullableContextOptions.Enable,
            "WARNINGS" => NullableContextOptions.Warnings,
            "ANNOTATIONS" => NullableContextOptions.Annotations,
            _ => NullableContextOptions.Disable,
        };
        var options = new CSharpCompilationOptions(
            kind,
            nullableContextOptions: nullable,
            allowUnsafe: Yes("unsafe"),
            checkOverflow: Yes("checked"));

        // Internals granted to a strong-named assembly are matched by its public key, so the key is given; nothing is signed.
        if (Yes("signassembly") && File.Exists(One("keyfile")))
        {
            options = options.WithCryptoKeyFile(Path.GetFullPath(One("keyfile"))).WithPublicSign(true);
        }

        return CSharpCompilation.Create(assembly, trees, references, options);
    }
}
