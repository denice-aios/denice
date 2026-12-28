// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Denice.LocatedTypes;

/// <summary>
/// The temporary decisions file (eng/type-decisions.yaml): a type's category where no built rule decides it yet, keyed by
/// the type's metadata name, each with the commit it was made at. It is scaffolding: every entry is to become a built rule
/// (<see cref="CategoryRules"/>), and the join counts its entries as outstanding work. The file is YAML; each entry is a
/// block of <c>key: value</c> lines starting <c>- type:</c>, a value in double quotes being a JSON string.
/// </summary>
internal static class TypeDecisions
{
    private static readonly char[] NameSeparators = ['.', '+'];

    /// <summary>Reads the decisions file; a missing file has no decisions.</summary>
    /// <param name="path">The file.</param>
    /// <returns>The decisions, in file order.</returns>
    /// <exception cref="InvalidDataException">An entry has no category or no commit, or a type is decided twice.</exception>
    internal static IReadOnlyList<TypeDecision> Read(string path)
    {
        var entries = new List<Dictionary<string, string>>();
        foreach (string raw in File.Exists(path) ? File.ReadLines(path) : [])
        {
            string line = raw.TrimEnd();
            if (line.TrimStart().StartsWith('#') || !line.Contains(": ", StringComparison.Ordinal))
            {
                continue;
            }

            bool starts = line.TrimStart().StartsWith("- ", StringComparison.Ordinal);
            string pair = starts ? line.TrimStart()[2..] : line.Trim();
            int colon = pair.IndexOf(": ", StringComparison.Ordinal);
            string key = pair[..colon], value = pair[(colon + 2)..].Trim();
            if (starts)
            {
                entries.Add(new Dictionary<string, string>(StringComparer.Ordinal));
            }

            if (entries.Count > 0 && !(starts && !string.Equals(key, "type", StringComparison.Ordinal)))
            {
                entries[^1][key] = value.StartsWith('"') ? JsonSerializer.Deserialize<string>(value)! : value;
            }
        }

        var decisions = entries.Select(entry => new TypeDecision(
            Value(entry, "type", path),
            Value(entry, "category", path),
            Value(entry, "commit", path),
            entry.GetValueOrDefault("reason"),
            entry.GetValueOrDefault("debt"))).ToList();
        string? twice = decisions.GroupBy(decision => decision.Type, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1)?.Key;
        return twice is null ? decisions : throw new InvalidDataException($"{path}: {twice} is decided twice");
    }

    /// <summary>
    /// Gets the types that most likely replaced a decided type that no longer exists: of the types with the same simple
    /// name, those whose names share the most parts with it; or, when there are none, the types declared in the file git says a file of that name was renamed to since the
    /// decision's commit. Shown, never applied.
    /// </summary>
    /// <param name="decision">The decision whose type no longer exists.</param>
    /// <param name="types">Every type that exists.</param>
    /// <param name="renames">The renames since a commit, cached per commit (<see cref="Renames"/>).</param>
    /// <returns>The likely types, and a note when git could not say.</returns>
    internal static (IReadOnlyList<string> Likely, string? Note) Likely(TypeDecision decision, IReadOnlyCollection<TypeTrace> types, Func<string, IReadOnlyList<(string From, string To)>?> renames)
    {
        string simple = SimpleName(decision.Type);
        TypeTrace[] sameName = types.Where(type => string.Equals(SimpleName(type.Name), simple, StringComparison.Ordinal)).ToArray();
        if (sameName.Length > 0)
        {
            // Of several, the ones whose names share the most parts (namespace and outer types) with the decided name.
            var parts = Parts(decision.Type).ToHashSet(StringComparer.Ordinal);
            int Shared(TypeTrace type) => Parts(type.Name).Count(parts.Contains);
            int best = sameName.Max(Shared);
            return (sameName.Where(type => Shared(type) == best).Select(type => type.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(), null);
        }

        if (renames(decision.Commit) is not { } renamed)
        {
            return ([], $"commit {decision.Commit} is not in this clone");
        }

        string[] files = renamed.Where(rename => string.Equals(Path.GetFileNameWithoutExtension(rename.From), simple, StringComparison.Ordinal)).Select(rename => rename.To + ":").ToArray();
        return (types.Where(type => files.Any(file => type.Site.StartsWith(file, StringComparison.Ordinal))).Select(type => type.Name).Order(StringComparer.Ordinal).ToArray(), null);
    }

    /// <summary>Gets the source files git says were renamed since <paramref name="commit"/>, or <see langword="null"/> when
    /// git cannot say (the commit is not in this clone).</summary>
    /// <param name="commit">The commit.</param>
    /// <returns>Each rename, from and to, relative to the repository root.</returns>
    internal static IReadOnlyList<(string From, string To)>? Renames(string commit)
    {
        if (GitPath() is not { } gitPath)
        {
            return null;
        }

        var start = new ProcessStartInfo(gitPath) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in new[] { "diff", "--find-renames", "--name-status", commit, "HEAD", "--", "src" })
        {
            start.ArgumentList.Add(argument);
        }

        using Process git = Process.Start(start)!;
        string output = git.StandardOutput.ReadToEnd();
        _ = git.StandardError.ReadToEnd();
        git.WaitForExit();
        return git.ExitCode != 0 ? null : output.Split('\n')
            .Select(line => line.Split('\t'))
            .Where(parts => parts.Length == 3 && parts[0].StartsWith('R'))
            .Select(parts => (parts[1], parts[2]))
            .ToArray();
    }

    // git, found on the PATH.
    private static string? GitPath() =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(directory => new[] { Path.Combine(directory, "git"), Path.Combine(directory, "git.exe") })
            .FirstOrDefault(File.Exists);

    // The parts of a type name: its namespace's parts and its outer and own type names.
    private static string[] Parts(string name) => name.Split(NameSeparators);

    // The last part of a type name, after its namespace and any outer type ('.' or '+').
    private static string SimpleName(string name) => name[(name.LastIndexOfAny(['.', '+']) + 1)..];

    private static string Value(Dictionary<string, string> entry, string key, string path) =>
        entry.TryGetValue(key, out string? value) && value.Length > 0 ? value : throw new InvalidDataException($"{path}: an entry has no {key}");
}
