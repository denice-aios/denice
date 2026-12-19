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
/// The located-types pass: restores, references only, the given projects never restored (<see cref="ReferenceRestore"/>), then
/// reads what every given project locates, for every given target OS at once
/// (<see cref="ProjectScan"/>), and writes the union to the output file, one tab-separated line per fact
/// (<see cref="Fact.Line"/>), sorted so the file is the same on every OS. A question unresolved on one OS but answered on
/// another (a per-OS project, which loads only for its own OS) is written only as answered. The file is rewritten only when
/// its text changes, so a build that changed no registration leaves it, and the binary categories file made from it,
/// untouched. It runs from the repository root, and names each registration's file relative to it. Exit code 0 when done;
/// 2 for a usage error.
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length != 3)
        {
            await Console.Error.WriteLineAsync("usage: LocatedTypes <output file> <rid;rid;...> <project list file>").ConfigureAwait(false);
            return 2;
        }

        string output = args[0];
        string[] rids = args[1].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var projects = new HashSet<string>(
            (await File.ReadAllLinesAsync(args[2]).ConfigureAwait(false)).Where(line => line.Trim().Length > 0).Select(Path.GetFullPath),
            StringComparer.Ordinal);

        await ReferenceRestore.RunAsync(projects, CancellationToken.None).ConfigureAwait(false);
        IReadOnlyCollection<Fact>[] perOs = await Task.WhenAll(rids.Select(rid => ProjectScan.FactsAsync(projects, rid, CancellationToken.None))).ConfigureAwait(false);
        List<Fact> facts = perOs.SelectMany(found => found).ToList();
        var answered = new HashSet<(string, string, string)>(facts.Where(fact => fact.Resolved).Select(fact => fact.Key));

        IEnumerable<string> lines = facts
            .Where(fact => fact.Resolved ? fact.Kind is not (ProjectScan.Load or ProjectScan.Read) : !answered.Contains(fact.Key))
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
