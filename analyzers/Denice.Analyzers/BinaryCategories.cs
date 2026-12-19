// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Denice.Analyzers;

/// <summary>
/// The binary categories the build computes (eng/binary-categories.targets) and hands every compilation as the additional
/// file <see cref="FileName"/>. It answers two questions: what is the category of this compilation's assembly, or of a
/// named assembly; and which types the whole solution locates (each binary's <c>located</c> and
/// <c>locatedImplementations</c> lists, written by the located-types pass, <see cref="LocatedRegistrations"/>). A binary the
/// file does not list (or a compilation given no file) has no category, so a rule decides for itself what an unlisted
/// assembly may do; a compilation given no file sees nothing located.
/// </summary>
internal sealed class BinaryCategories
{
    /// <summary>The file name of the categories file among a compilation's additional files. The single owner of this
    /// value, matching <c>DeniceBinaryCategoriesFile</c> in eng/binary-categories.targets.</summary>
    internal const string FileName = "binary-categories.yaml";

    private const string NamePrefix = "- name:";

    private const string TypePrefix = "type:";

    private const string LocatedPrefix = "located:";

    private const string LocatedImplementationsPrefix = "locatedImplementations:";

    private readonly ImmutableDictionary<string, BinaryCategory> byName;

    private BinaryCategories(ImmutableDictionary<string, BinaryCategory> byName, ImmutableHashSet<string> located)
    {
        this.byName = byName;
        Located = located;
    }

    /// <summary>
    /// Gets the metadata name of every type any binary of the solution locates: the union of every binary's
    /// <c>located</c> and <c>locatedImplementations</c> lists.
    /// </summary>
    internal ImmutableHashSet<string> Located { get; }

    /// <summary>
    /// Reads the categories file from a compilation's additional files.
    /// </summary>
    /// <param name="options">The analyzer options of the compilation under analysis.</param>
    /// <param name="cancellationToken">The analysis cancellation token.</param>
    /// <returns>The categories, empty when the compilation was given no categories file.</returns>
    internal static BinaryCategories Read(AnalyzerOptions options, CancellationToken cancellationToken)
    {
        AdditionalText? file = options.AdditionalFiles.FirstOrDefault(
            additional => string.Equals(Path.GetFileName(additional.Path), FileName, StringComparison.Ordinal));
        SourceText? text = file?.GetText(cancellationToken);
        return Parse(text?.ToString() ?? string.Empty);
    }

    /// <summary>
    /// Parses the categories file's text: a <c>binaries</c> list of <c>name</c>/<c>type</c> entries, the type one of
    /// <c>production</c>, <c>test</c> or <c>analyzer</c> (an entry with any other type has no category), each with its
    /// <c>located</c> and <c>locatedImplementations</c> lists of type metadata names.
    /// </summary>
    /// <param name="yaml">The file's text.</param>
    /// <returns>The categories the text lists.</returns>
    internal static BinaryCategories Parse(string yaml)
    {
        ImmutableDictionary<string, BinaryCategory>.Builder categories =
            ImmutableDictionary.CreateBuilder<string, BinaryCategory>(StringComparer.Ordinal);
        ImmutableHashSet<string>.Builder located = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        string? name = null;
        foreach (string rawLine in yaml.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.StartsWith(NamePrefix, StringComparison.Ordinal))
            {
                name = line.Substring(NamePrefix.Length).Trim();
            }
            else if (name is not null && line.StartsWith(TypePrefix, StringComparison.Ordinal)
                && CategoryNamed(line.Substring(TypePrefix.Length).Trim()) is { } category)
            {
                categories[name] = category;
            }
            else if (name is not null && (ListAfter(line, LocatedPrefix) ?? ListAfter(line, LocatedImplementationsPrefix)) is { } names)
            {
                located.UnionWith(names);
            }
        }

        return new BinaryCategories(categories.ToImmutable(), located.ToImmutable());
    }

    /// <summary>Gets the category of the assembly named <paramref name="assemblyName"/>.</summary>
    /// <param name="assemblyName">The .NET assembly name, or the Rust package name.</param>
    /// <returns>The category, or <see langword="null"/> when the file does not list the name.</returns>
    internal BinaryCategory? CategoryOf(string assemblyName)
    {
        return byName.TryGetValue(assemblyName, out BinaryCategory category) ? category : null;
    }

    /// <summary>Gets the category of the assembly <paramref name="compilation"/> compiles.</summary>
    /// <param name="compilation">The compilation under analysis.</param>
    /// <returns>The category, or <see langword="null"/> when the file does not list the assembly.</returns>
    internal BinaryCategory? CategoryOf(Compilation compilation)
    {
        return compilation.AssemblyName is { } assemblyName ? CategoryOf(assemblyName) : null;
    }

    // The entries of a one-line list "<prefix> [a, b]", or null when the line is not that list.
    private static IEnumerable<string>? ListAfter(string line, string prefix)
    {
        if (!line.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        string list = line.Substring(prefix.Length).Trim().TrimStart('[').TrimEnd(']');
        return list.Split(',').Select(entry => entry.Trim()).Where(entry => entry.Length > 0);
    }

    private static BinaryCategory? CategoryNamed(string type)
    {
        return type switch
        {
            "production" => BinaryCategory.Production,
            "test" => BinaryCategory.Test,
            "analyzer" => BinaryCategory.Analyzer,
            _ => null,
        };
    }
}
