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
/// file <see cref="FileName"/>. It answers three questions: what is the category of this compilation's assembly, or of a
/// named assembly; which types the whole solution locates (each binary's <c>located</c> and
/// <c>locatedImplementations</c> lists, written by the located-types pass, <see cref="LocatedRegistrations"/>); and, per
/// target OS, which binaries ship on it (each binary's <c>runsOn</c> list) and which types the registrations its composition
/// root reaches locate (<c>startsOn</c> and <c>registers</c>). A binary the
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

    private const string RunsOnPrefix = "runsOn:";

    private const string LocatedCompletePrefix = "locatedComplete:";

    private const string RegistersPrefix = "registers:";

    private const string StartsOnPrefix = "startsOn:";

    private const string ForwardsPrefix = "forwards:";

    private readonly ImmutableDictionary<string, BinaryCategory> byName;

    private readonly ImmutableDictionary<string, ImmutableArray<string>> runsOn;

    private readonly ImmutableDictionary<string, ImmutableHashSet<string>> locatedOn;

    private readonly ImmutableDictionary<string, ImmutableArray<string>> unreadOn;

    private BinaryCategories(
        ImmutableDictionary<string, BinaryCategory> byName,
        ImmutableHashSet<string> located,
        ImmutableDictionary<string, ImmutableArray<string>> runsOn,
        ImmutableDictionary<string, ImmutableHashSet<string>> locatedOn,
        ImmutableDictionary<string, ImmutableArray<string>> unreadOn,
        ImmutableHashSet<string> forwarded)
    {
        this.byName = byName;
        this.runsOn = runsOn;
        this.locatedOn = locatedOn;
        this.unreadOn = unreadOn;
        Located = located;
        Forwarded = forwarded;
    }

    /// <summary>
    /// Gets the metadata name of every type any binary of the solution locates: the union of every binary's
    /// <c>located</c> and <c>locatedImplementations</c> lists.
    /// </summary>
    internal ImmutableHashSet<string> Located { get; }

    /// <summary>
    /// Gets every type parameter, of any binary, that reaches the lookup (<see cref="LookupForwarders"/>): the union of
    /// every binary's <c>forwards</c> list, named by <see cref="LookupForwarders.Id"/>.
    /// </summary>
    internal ImmutableHashSet<string> Forwarded { get; }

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
    /// <c>located</c> and <c>locatedImplementations</c> lists of type metadata names, its <c>runsOn</c> list of runtime
    /// identifiers, whether its located list is complete (<c>locatedComplete</c>; an entry without it is complete), the
    /// <c>Register</c> methods its registrations call on each OS (<c>registers</c>, <c>rid:assembly</c> entries), and the
    /// OSes whose <c>ServiceLookup.Start</c> is given its <c>Register</c> (<c>startsOn</c>), and the type parameters it
    /// declares that reach the lookup (<c>forwards</c>).
    /// </summary>
    /// <param name="yaml">The file's text.</param>
    /// <returns>The categories the text lists.</returns>
    internal static BinaryCategories Parse(string yaml)
    {
        ImmutableDictionary<string, BinaryCategory>.Builder categories =
            ImmutableDictionary.CreateBuilder<string, BinaryCategory>(StringComparer.Ordinal);
        ImmutableHashSet<string>.Builder located = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        Dictionary<string, List<string>> locatedBy = new(StringComparer.Ordinal);
        ImmutableDictionary<string, ImmutableArray<string>>.Builder ridsBy =
            ImmutableDictionary.CreateBuilder<string, ImmutableArray<string>>(StringComparer.Ordinal);
        HashSet<string> incomplete = new(StringComparer.Ordinal);
        List<(string Rid, string From, string To)> registers = [];
        List<(string Rid, string Binary)> starts = [];
        ImmutableHashSet<string>.Builder forwarded = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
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
            else if (name is not null && ListAfter(line, LocatedPrefix) is { } locatedNames)
            {
                List<string> names = [.. locatedNames];
                located.UnionWith(names);
                locatedBy[name] = names;
            }
            else if (name is not null && ListAfter(line, LocatedImplementationsPrefix) is { } implementations)
            {
                located.UnionWith(implementations);
            }
            else if (name is not null && ListAfter(line, RunsOnPrefix) is { } rids)
            {
                ridsBy[name] = [.. rids];
            }
            else if (name is not null && ListAfter(line, RegistersPrefix) is { } calls)
            {
                registers.AddRange(calls.Select(call => call.Split(':')).Where(call => call.Length == 2).Select(call => (call[0], name!, call[1])));
            }
            else if (name is not null && ListAfter(line, ForwardsPrefix) is { } parameters)
            {
                forwarded.UnionWith(parameters);
            }
            else if (name is not null && ListAfter(line, StartsOnPrefix) is { } roots)
            {
                starts.AddRange(roots.Select(rid => (rid, name!)));
            }
            else if (name is not null && line.StartsWith(LocatedCompletePrefix, StringComparison.Ordinal)
                && string.Equals(line.Substring(LocatedCompletePrefix.Length).Trim(), "false", StringComparison.Ordinal))
            {
                incomplete.Add(name);
            }
        }

        (ImmutableDictionary<string, ImmutableHashSet<string>> locatedByOs, ImmutableDictionary<string, ImmutableArray<string>> unreadByOs) =
            PerOs(locatedBy, ridsBy, incomplete, starts, registers);
        return new BinaryCategories(categories.ToImmutable(), located.ToImmutable(), ridsBy.ToImmutable(), locatedByOs, unreadByOs, forwarded.ToImmutable());
    }

    /// <summary>
    /// Gets the target OSes (one runtime identifier each, as the build names them) whose shipped closure holds the binary
    /// named <paramref name="assemblyName"/>: its <c>runsOn</c> list.
    /// </summary>
    /// <param name="assemblyName">The .NET assembly name, or the Rust package name.</param>
    /// <returns>The runtime identifiers; empty when the file does not list the binary or it ships on no OS.</returns>
    internal ImmutableArray<string> RunsOn(string assemblyName)
    {
        return runsOn.TryGetValue(assemblyName, out ImmutableArray<string> rids) ? rids : ImmutableArray<string>.Empty;
    }

    /// <summary>
    /// Gets the binaries that run on <paramref name="rid"/> whose registrations the located-types pass could not all read
    /// (<c>locatedComplete: false</c>): what the OS registers may be more than the file lists. A build that restored only
    /// some projects has them.
    /// </summary>
    /// <param name="rid">The target OS's runtime identifier.</param>
    /// <returns>The binaries' names, in order; empty when every registration on the OS was read.</returns>
    internal ImmutableArray<string> UnreadOn(string rid)
    {
        return unreadOn.TryGetValue(rid, out ImmutableArray<string> binaries) ? binaries : ImmutableArray<string>.Empty;
    }

    /// <summary>
    /// Gets a value indicating whether a registration reached on <paramref name="rid"/> locates the type named
    /// <paramref name="metadataName"/>: the type is in the <c>located</c> list of a binary whose <c>Register</c> that OS's
    /// composition root reaches (<c>startsOn</c>, then <c>registers</c>); a binary that ships but is never registered
    /// registers nothing.
    /// </summary>
    /// <param name="rid">The target OS's runtime identifier.</param>
    /// <param name="metadataName">The type's metadata name, as <see cref="LocatedRegistrations.NameOf"/> spells it.</param>
    /// <returns><see langword="true"/> when the type is registered on that OS.</returns>
    internal bool IsLocatedOn(string rid, string metadataName)
    {
        return locatedOn.TryGetValue(rid, out ImmutableHashSet<string>? names) && names.Contains(metadataName);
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

    // Each OS's located types and its binaries the pass could not read wholly.
    private static (ImmutableDictionary<string, ImmutableHashSet<string>> Located, ImmutableDictionary<string, ImmutableArray<string>> Unread) PerOs(
        Dictionary<string, List<string>> locatedBy,
        ImmutableDictionary<string, ImmutableArray<string>>.Builder ridsBy,
        HashSet<string> incomplete,
        List<(string Rid, string Binary)> starts,
        List<(string Rid, string From, string To)> registers)
    {
        // Each OS's located types: what the binaries whose Register that OS's composition root reaches locate (their
        // located lists, not their implementations: a registration hands out its T, never the class its factory makes).
        ImmutableDictionary<string, ImmutableHashSet<string>> locatedByOs = Reached(starts, registers)
            .GroupBy(entry => entry.Rid, StringComparer.Ordinal)
            .ToImmutableDictionary(
                os => os.Key,
                os => os.SelectMany(entry => locatedBy.TryGetValue(entry.Binary, out List<string>? names) ? names : Enumerable.Empty<string>()).ToImmutableHashSet(StringComparer.Ordinal),
                StringComparer.Ordinal);

        // Each OS's binaries the located-types pass could not read wholly: what the OS registers may be more than is listed.
        ImmutableDictionary<string, ImmutableArray<string>> unreadByOs = ridsBy
            .Where(binary => incomplete.Contains(binary.Key))
            .SelectMany(binary => binary.Value.Select(rid => (Rid: rid, Binary: binary.Key)))
            .GroupBy(entry => entry.Rid, StringComparer.Ordinal)
            .ToImmutableDictionary(os => os.Key, os => os.Select(entry => entry.Binary).OrderBy(binary => binary, StringComparer.Ordinal).ToImmutableArray(), StringComparer.Ordinal);

        return (locatedByOs, unreadByOs);
    }

    // Each OS's binaries whose Register is reached: from the binary whose Register ServiceLookup.Start is given on that OS
    // (startsOn), along the Register calls each registration makes on that OS (registers), to any depth.
    private static HashSet<(string Rid, string Binary)> Reached(List<(string Rid, string Binary)> starts, List<(string Rid, string From, string To)> registers)
    {
        var reached = new HashSet<(string Rid, string Binary)>(starts);
        var pending = new Queue<(string Rid, string Binary)>(reached);
        while (pending.Count > 0)
        {
            (string rid, string binary) = pending.Dequeue();
            List<string> called = registers
                .Where(call => string.Equals(call.Rid, rid, StringComparison.Ordinal) && string.Equals(call.From, binary, StringComparison.Ordinal))
                .Select(call => call.To)
                .ToList();
            foreach (string newly in called.Where(to => reached.Add((rid, to))))
            {
                pending.Enqueue((rid, newly));
            }
        }

        return reached;
    }
}
