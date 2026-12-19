// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Denice.Analyzers;

namespace Denice.LocatedTypes;

/// <summary>
/// Restores, references only, every given project with no restore output yet, before the pass reads them
/// (<see cref="LocatedRestore"/> decides which and how), one at a time with the <c>dotnet</c> running the pass. It writes
/// to standard output, which the build logs, each project it restored and how long that took, then what the restores
/// added to the global packages folder (the packages downloaded, their <c>.nupkg</c> bytes, and their size on disk) and
/// the total time, so a build log shows what option D cost on that host. A restore that fails is written to standard error
/// and the pass goes on: that project's registrations then do not resolve, and the pass reports it unread
/// (<see cref="ProjectScan"/>), never a shorter list.
/// </summary>
internal static class ReferenceRestore
{
    private const string Prefix = "Denice located types: ";

    private const double Megabyte = 1024 * 1024;

    /// <summary>Restores the projects in <paramref name="projects"/> that were never restored.</summary>
    /// <param name="projects">The full paths of the project files.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>A task that completes when every restore has ended.</returns>
    internal static async Task RunAsync(IEnumerable<string> projects, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> unrestored = LocatedRestore.Unrestored(projects, File.Exists);
        if (unrestored.Count == 0)
        {
            return;
        }

        string dotnet = Environment.ProcessPath ?? "dotnet";
        (int listed, string listing) = await RunProcessAsync(dotnet, ["nuget", "locals", "global-packages", "--list"], cancellationToken).ConfigureAwait(false);
        string? packages = listed == 0 ? GlobalPackagesIn(listing) : null;
        HashSet<string> before = PackagesIn(packages);
        var total = Stopwatch.StartNew();
        foreach (string project in unrestored)
        {
            var one = Stopwatch.StartNew();
            (int exitCode, string output) = await RunProcessAsync(dotnet, LocatedRestore.Arguments(project), cancellationToken).ConfigureAwait(false);
            if (exitCode == 0)
            {
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{Prefix}restored {Path.GetFileName(project)} (references only) in {one.Elapsed.TotalSeconds:F1} s"));
            }
            else
            {
                await Console.Error.WriteLineAsync($"{Prefix}restoring {project} (references only) failed with exit code {exitCode}:\n{output}").ConfigureAwait(false);
            }
        }

        List<string> added = PackagesIn(packages).Except(before, StringComparer.Ordinal).ToList();
        long downloaded = added.Sum(package => Bytes(package, "*.nupkg"));
        long onDisk = added.Sum(package => Bytes(package, "*"));
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{Prefix}restored {unrestored.Count} projects, references only, in {total.Elapsed.TotalSeconds:F1} s: {added.Count} packages downloaded into {packages ?? "an unknown global packages folder"}, {downloaded / Megabyte:F1} MB of .nupkg files, {onDisk / Megabyte:F1} MB on disk"));
    }

    // The global packages folder "dotnet nuget locals global-packages --list" names, or null.
    private static string? GlobalPackagesIn(string listing)
    {
        const string Label = "global-packages:";
        string? line = listing.Split('\n').Select(entry => entry.Trim()).FirstOrDefault(entry => entry.StartsWith(Label, StringComparison.Ordinal));
        return line is null ? null : line[Label.Length..].Trim();
    }

    // Every package version folder (id/version) in the global packages folder.
    private static HashSet<string> PackagesIn(string? root) =>
        root is not null && Directory.Exists(root)
            ? new HashSet<string>(Directory.EnumerateDirectories(root).SelectMany(Directory.EnumerateDirectories), StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

    private static long Bytes(string folder, string pattern) =>
        Directory.EnumerateFiles(folder, pattern, SearchOption.AllDirectories).Sum(file => new FileInfo(file).Length);

    // Runs dotnet with the arguments; its exit code and its standard output and error together.
    private static async Task<(int ExitCode, string Output)> RunProcessAsync(string dotnet, IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(dotnet) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException($"could not start {dotnet}");
        Task<string> output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return (process.ExitCode, await output.ConfigureAwait(false) + await error.ConfigureAwait(false));
    }
}
