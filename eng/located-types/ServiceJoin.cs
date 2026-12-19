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
/// The join: reads the facts files every production project's compile wrote (<see cref="ProjectServiceScan"/>, under each
/// project's obj folder, one per RID), merges them and writes the types file (<see cref="TypeTable"/>). It reads no
/// source but to check freshness. For every production assembly of every OS (the expected list, one
/// <c>rid&lt;tab&gt;assembly</c> per line, as the binary categories pass found the packaged project's closure) it takes the
/// newest facts file of that OS whose scan read the assembly, preferring one whose source files all still have the hashes
/// it read. Each assembly that has no such current file for some OS is marked <c>outOfDate</c>, naming the OS and why: its
/// facts are stale (a source file changed since that compile), it was never built for that OS here, or its scan failed. An
/// assembly with no facts from any OS says <c>facts: none</c> and has no types. <c>complete: true</c> only when nothing is
/// out of date. The file is rewritten only when its text changes.
/// </summary>
internal static class ServiceJoin
{
    /// <summary>
    /// Joins the facts files of the given projects into the services file.
    /// </summary>
    /// <param name="expectedFile">The expected list: one <c>rid&lt;tab&gt;assembly</c> per line.</param>
    /// <param name="projectListFile">The project files, one path per line; their obj folders hold the facts files.</param>
    /// <param name="decisionsFile">The temporary decisions file (<see cref="TypeDecisions"/>).</param>
    /// <param name="output">The types file to write (<see cref="TypeTable"/>).</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The out-of-date production assembly and OS pairs, each as <c>&lt;assembly&gt;: &lt;os&gt; &lt;why&gt;</c>; none
    /// when the file says <c>complete: true</c>.</returns>
    internal static async Task<IReadOnlyList<string>> RunAsync(string expectedFile, string projectListFile, string decisionsFile, string output, CancellationToken cancellationToken)
    {
        HashSet<(string Os, string Assembly)> expected = (await File.ReadAllLinesAsync(expectedFile, cancellationToken).ConfigureAwait(false))
            .Select(line => line.Split('\t'))
            .Where(parts => parts.Length == 2)
            .Select(parts => (OsOf(parts[0]), parts[1].Trim()))
            .ToHashSet();
        var found = (await File.ReadAllLinesAsync(projectListFile, cancellationToken).ConfigureAwait(false))
            .Where(line => line.Trim().Length > 0)
            .Select(project => Path.Combine(Path.GetDirectoryName(project.Trim())!, "obj"))
            .Where(Directory.Exists)
            .SelectMany(obj => Directory.EnumerateFiles(obj, "*" + FactFile.NameMarker + "*" + FactFile.Extension, SearchOption.AllDirectories))
            .Select(path => (Facts: ReadOrSay(path), Written: File.GetLastWriteTimeUtc(path)))
            .ToLookup(file => (OsOf(file.Facts.Rid), file.Facts.Assembly));

        var hashes = new Dictionary<string, string?>(StringComparer.Ordinal);
        string? Changed(FactFile facts) => facts.Sources
            .Where(source => !string.Equals(CurrentHash(source.Path, hashes), source.Hash, StringComparison.Ordinal))
            .Select(source => source.Path)
            .FirstOrDefault();

        var outOfDate = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var traces = new ServiceTraces();
        foreach ((string os, string assembly) in expected.OrderBy(pair => pair.Assembly, StringComparer.Ordinal).ThenBy(pair => pair.Os, StringComparer.Ordinal))
        {
            FactFile[] candidates = found[(os, assembly)].OrderByDescending(file => file.Written).Select(file => file.Facts).ToArray();
            FactFile[] scanned = candidates.Where(facts => string.Equals(facts.Status, FactFile.Scanned, StringComparison.Ordinal)).ToArray();
            FactFile? current = scanned.FirstOrDefault(facts => Changed(facts) is null);
            if (scanned.Length > 0)
            {
                traces.Add((current ?? scanned[0]).Traces);
            }

            if (current is null)
            {
                string why = WhyOutOfDate(candidates, scanned, Changed);
                if (!outOfDate.TryGetValue(assembly, out List<string>? marks))
                {
                    outOfDate[assembly] = marks = [];
                }

                marks.Add($"{os} {why}");
                if (candidates.Length > 0 && scanned.Length == 0)
                {
                    await Console.Out.WriteLineAsync($"Denice types: {assembly} for {os}: {candidates[0].Status}").ConfigureAwait(false);
                }
            }
        }

        string text = TypeTable.Text(traces, TypeDecisions.Read(decisionsFile), expected.Select(pair => pair.Assembly).ToHashSet(StringComparer.Ordinal), outOfDate, TypeDecisions.Renames);
        int pairs = outOfDate.Values.Sum(marks => marks.Count);
        await Console.Out.WriteLineAsync(pairs == 0
            ? $"Denice types written: {output}"
            : $"Denice types written, with {pairs} production assembly and OS pairs out of date (marked in the file): {output}").ConfigureAwait(false);

        await WriteIfChangedAsync(output, text, cancellationToken).ConfigureAwait(false);
        return outOfDate.OrderBy(pair => pair.Key, StringComparer.Ordinal).SelectMany(pair => pair.Value.Select(mark => $"{pair.Key}: {mark}")).ToArray();
    }

    // Writes the types file only when its text changes.
    private static async Task WriteIfChangedAsync(string output, string text, CancellationToken cancellationToken)
    {
        if (!File.Exists(output) || !string.Equals(await File.ReadAllTextAsync(output, cancellationToken).ConfigureAwait(false), text, StringComparison.Ordinal))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            await File.WriteAllTextAsync(output, text, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        }
    }

    // A facts file this scan cannot read (an older scan's) counts as one whose scan failed; its OS and assembly come from
    // its name, <assembly>.services.<rid>.tsv.
    private static FactFile ReadOrSay(string path)
    {
        try
        {
            return FactFile.Read(path);
        }
        catch (InvalidDataException unreadable)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            int marker = name.LastIndexOf(FactFile.NameMarker, StringComparison.Ordinal);
            return new FactFile(name[..marker], name[(marker + FactFile.NameMarker.Length)..], "unreadable: " + unreadable.Message, [], new ServiceTraces());
        }
    }

    // The OS a RID targets: its part before the first dash (osx, linux, win).
    private static string OsOf(string rid) => rid.Split('-')[0];

    private static string? CurrentHash(string path, Dictionary<string, string?> hashes)
    {
        if (!hashes.TryGetValue(path, out string? hash))
        {
            hashes[path] = hash = File.Exists(path) ? FactFile.HashOf(path) : null;
        }

        return hash;
    }

    // Why an OS has no current facts for an assembly: the newest scanned facts are stale, its scan failed, or it was never
    // built for that OS here.
    private static string WhyOutOfDate(FactFile[] candidates, FactFile[] scanned, Func<FactFile, string?> changed)
    {
        if (scanned.Length > 0)
        {
            return $"stale ({changed(scanned[0])} changed since its compile for {scanned[0].Rid})";
        }

        return candidates.Length > 0 ? "not read (its scan failed)" : "never built";
    }
}
