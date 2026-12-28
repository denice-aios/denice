// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Denice.LocatedTypes;

/// <summary>
/// The located-types pass: restores every given project for every given target OS, source only
/// (<see cref="ProjectScan.RestoreAsync"/>), then reads what every given project locates, for every given target OS at once
/// (<see cref="ProjectScan"/>), and writes the union to the output file, one tab-separated line per fact
/// (<see cref="Fact.Line"/>), sorted so the file is the same on every OS. A question unresolved on one OS but answered on
/// another (a per-OS project, which loads only for its own OS) is written only as answered. The file is rewritten only when
/// its text changes, so a build that changed no registration leaves it, and the binary categories file made from it,
/// untouched; it is written to a temporary file beside it and moved into place, so a pass stopped part way never leaves a
/// partial file. It runs from the repository root, and names each registration's file relative to it. The same tool also
/// runs the services scan of one project after its compile (<c>scan</c>, <see cref="ProjectServiceScan"/>) and the join of
/// every project's facts files into the types file (<c>join</c>, <see cref="ServiceJoin"/>), both from eng/types.targets;
/// with <c>--require-complete</c> the join exits 3 when the file says <c>complete: false</c>, naming each out-of-date
/// assembly and OS on its error output. Exit code 0 when done; 2 for a usage error; for the pass, 3 when a project did not
/// load for a target OS it is for (an unresolved load: it failed to load, or its registration files do not bind,
/// <see cref="ProjectScan"/>; only a per-OS project, and what depends on it, is not for another OS), even if another OS
/// loaded it, or loaded for no target OS at all; 4 when the restore before the load failed
/// (<see cref="ProjectScan.RestoreAsync"/>). The file is still written on 3, with the unresolved loads in it, and each one
/// is written to the error output, so the build fails naming them.
/// </summary>
internal static class Program
{
    // The join's option that fails it when the types file is not complete (eng/types.targets, DeniceTypesRequireComplete).
    private const string RequireComplete = "--require-complete";

    private static async Task<int> Main(string[] args)
    {
        if (await SubcommandAsync(args).ConfigureAwait(false) is int done)
        {
            return done;
        }

        string output = args[0];
        string[] rids = args[1].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var projects = new HashSet<string>(
            (await File.ReadAllLinesAsync(args[2]).ConfigureAwait(false)).Where(line => line.Trim().Length > 0).Select(Path.GetFullPath),
            StringComparer.Ordinal);

        string? restoreFailure = await ProjectScan.RestoreAsync(projects, rids, Path.ChangeExtension(args[2], ".slnx"), CancellationToken.None).ConfigureAwait(false);
        if (restoreFailure is not null)
        {
            await Console.Error.WriteLineAsync($"LocatedTypes: {restoreFailure}").ConfigureAwait(false);
            return 4;
        }

        IReadOnlyCollection<Fact>[] perOs = await Task.WhenAll(rids.Select(rid => ProjectScan.FactsAsync(projects, rid, CancellationToken.None))).ConfigureAwait(false);
        List<Fact> facts = perOs.SelectMany(found => found).ToList();

        // A project that loaded for no target OS, whether or not the workspace said why, is an unresolved load.
        var loaded = new HashSet<string>(facts.Where(fact => fact.Resolved && IsLoad(fact)).Select(fact => fact.Site), StringComparer.Ordinal);
        var explained = new HashSet<string>(facts.Where(fact => !fact.Resolved && IsLoad(fact)).Select(fact => fact.Site), StringComparer.Ordinal);
        facts.AddRange(projects.Where(project => !loaded.Contains(project) && !explained.Contains(project)).Select(project => new Fact("-", project, ProjectScan.Load, "loaded for no target OS", Resolved: false)));
        var answered = new HashSet<(string, string, string)>(facts.Where(fact => fact.Resolved).Select(fact => fact.Key));

        // An unresolved load is never answered by another OS's load: every project loads for every OS it is for.
        IEnumerable<string> lines = facts
            .Where(fact => fact.Resolved ? fact.Kind is not (ProjectScan.Load or ProjectScan.Read) : IsLoad(fact) || !answered.Contains(fact.Key))
            .Select(fact => fact.Line)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
        string text = string.Concat(lines.Select(line => line + "\n"));

        if (!File.Exists(output) || !string.Equals(await File.ReadAllTextAsync(output).ConfigureAwait(false), text, StringComparison.Ordinal))
        {
            await WriteWholeAsync(output, text).ConfigureAwait(false);
        }

        Fact[] unresolvedLoads = facts.Where(fact => !fact.Resolved && IsLoad(fact)).ToArray();
        if (unresolvedLoads.Length > 0)
        {
            string[] names = unresolvedLoads.Select(fact => Path.GetFileName(fact.Site)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            await Console.Error.WriteLineAsync($"LocatedTypes: {names.Length} project(s) did not load for every target OS they are for ({string.Join(", ", names)}); their registrations may be missing from {output}.").ConfigureAwait(false);
            foreach (string line in unresolvedLoads.Select(fact => fact.Line).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                await Console.Error.WriteLineAsync($"LocatedTypes: {line}").ConfigureAwait(false);
            }

            return 3;
        }

        return 0;
    }

    // The scan of one project and the join of every project's facts files (eng/types.targets), or the usage on arguments
    // that fit nothing; null for the pass's own arguments.
    private static async Task<int?> SubcommandAsync(string[] args)
    {
        if (args is ["scan", string scanList, string scanFacts])
        {
            await ProjectServiceScan.RunAsync(scanList, scanFacts, CancellationToken.None).ConfigureAwait(false);
            return 0;
        }

        if (args is ["join", string joinExpected, string joinProjects, string joinDecisions, string joinTypes, .. var joinOptions]
            && joinOptions is [] or [RequireComplete])
        {
            return await JoinAsync(joinExpected, joinProjects, joinDecisions, joinTypes, joinOptions.Length > 0).ConfigureAwait(false);
        }

        if (args.Length != 3)
        {
            await Console.Error.WriteLineAsync("usage: LocatedTypes <output file> <rid;rid;...> <project list file> | scan <list file> <facts file> | join <expected file> <project list file> <decisions file> <types file> [--require-complete]").ConfigureAwait(false);
            return 2;
        }

        return null;
    }

    // The join of every project's facts files into the types file; when it must be complete and is not, exit code 3 and each
    // out-of-date assembly and OS on the error output.
    private static async Task<int> JoinAsync(string expected, string projects, string decisions, string types, bool requireComplete)
    {
        IReadOnlyList<string> outOfDate = await ServiceJoin.RunAsync(expected, projects, decisions, types, CancellationToken.None).ConfigureAwait(false);
        if (!requireComplete || outOfDate.Count == 0)
        {
            return 0;
        }

        await Console.Error.WriteLineAsync($"LocatedTypes: {types} says complete: false; {outOfDate.Count} production assembly and OS pair(s) are out of date.").ConfigureAwait(false);
        foreach (string pair in outOfDate)
        {
            await Console.Error.WriteLineAsync($"LocatedTypes: {pair}").ConfigureAwait(false);
        }

        return 3;
    }

    private static bool IsLoad(Fact fact) => string.Equals(fact.Kind, ProjectScan.Load, StringComparison.Ordinal);

    // Writes the whole text to a temporary file beside the output, then moves it over the output, so a reader never sees a
    // partial file.
    private static async Task WriteWholeAsync(string output, string text)
    {
        string full = Path.GetFullPath(output);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        string temporary = full + "." + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".tmp";
        await File.WriteAllTextAsync(temporary, text, new UTF8Encoding(false)).ConfigureAwait(false);
        File.Move(temporary, full, overwrite: true);
    }
}
