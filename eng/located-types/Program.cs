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
/// The located-types pass: reads what every given project locates, for every given target OS at once
/// (<see cref="ProjectScan"/>), and writes the union to the output file, one tab-separated line per fact
/// (<see cref="Fact.Line"/>), sorted so the file is the same on every OS. A question unresolved on one OS but answered on
/// another (a per-OS project, which loads only for its own OS) is written only as answered. The file is rewritten only when
/// its text changes, so a build that changed no registration leaves it, and the binary categories file made from it,
/// untouched. It runs from the repository root, and names each registration's file relative to it. The same tool also runs
/// the services scan of one project after its compile (<c>scan</c>, <see cref="ProjectServiceScan"/>) and the join of
/// every project's facts files into the types file (<c>join</c>, <see cref="ServiceJoin"/>), both from eng/types.targets; with
/// <c>--require-complete</c> the join exits 3 when the file says <c>complete: false</c>, naming each out-of-date assembly and
/// OS on its error output. Exit code 0 when done; 2 for a usage error.
/// </summary>
internal static class Program
{
    // The join's option that fails it when the types file is not complete (eng/types.targets, DeniceTypesRequireComplete).
    private const string RequireComplete = "--require-complete";

    private static async Task<int> Main(string[] args)
    {
        if (args is ["scan", string scanList, string scanFacts])
        {
            await ProjectServiceScan.RunAsync(scanList, scanFacts, CancellationToken.None).ConfigureAwait(false);
            return 0;
        }

        if (args is ["join", string joinExpected, string joinProjects, string joinDecisions, string joinTypes, .. var joinOptions]
            && joinOptions is [] or [RequireComplete])
        {
            IReadOnlyList<string> outOfDate = await ServiceJoin.RunAsync(joinExpected, joinProjects, joinDecisions, joinTypes, CancellationToken.None).ConfigureAwait(false);
            if (joinOptions.Length == 0 || outOfDate.Count == 0)
            {
                return 0;
            }

            await Console.Error.WriteLineAsync($"LocatedTypes: {joinTypes} says complete: false; {outOfDate.Count} production assembly and OS pair(s) are out of date.").ConfigureAwait(false);
            foreach (string pair in outOfDate)
            {
                await Console.Error.WriteLineAsync($"LocatedTypes: {pair}").ConfigureAwait(false);
            }

            return 3;
        }

        if (args.Length != 3)
        {
            await Console.Error.WriteLineAsync("usage: LocatedTypes <output file> <rid;rid;...> <project list file> | scan <list file> <facts file> | join <expected file> <project list file> <decisions file> <types file> [--require-complete]").ConfigureAwait(false);
            return 2;
        }

        string output = args[0];
        string[] rids = args[1].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var projects = new HashSet<string>(
            (await File.ReadAllLinesAsync(args[2]).ConfigureAwait(false)).Where(line => line.Trim().Length > 0).Select(Path.GetFullPath),
            StringComparer.Ordinal);

        IReadOnlyCollection<Fact>[] perOs = await Task.WhenAll(rids.Select(rid => ProjectScan.FactsAsync(projects, rid, CancellationToken.None))).ConfigureAwait(false);
        List<Fact> facts = perOs.SelectMany(found => found).ToList();
        var answered = new HashSet<(string, string, string)>(facts.Where(fact => fact.Resolved).Select(fact => fact.Key));

        IEnumerable<string> lines = facts
            .Where(fact => fact.Resolved ? !string.Equals(fact.Kind, "load", StringComparison.Ordinal) : !answered.Contains(fact.Key))
            .Select(fact => fact.Line)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
        string text = string.Concat(lines.Select(line => line + "\n"));

        if (!File.Exists(output) || !string.Equals(await File.ReadAllTextAsync(output).ConfigureAwait(false), text, StringComparison.Ordinal))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            await File.WriteAllTextAsync(output, text, new UTF8Encoding(false)).ConfigureAwait(false);
        }

        return 0;
    }
}
