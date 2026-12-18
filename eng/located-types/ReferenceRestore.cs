// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Denice.Analyzers;

namespace Denice.LocatedTypes;

/// <summary>
/// Restores, references only, every given project with no restore output yet, before the pass reads them
/// (<see cref="LocatedRestore"/> decides which and how), one at a time with the <c>dotnet</c> running the pass. A restore
/// that fails is written to standard error and the pass goes on: that project's registrations then do not resolve, and the
/// pass reports it unread (<see cref="ProjectScan"/>), never a shorter list.
/// </summary>
internal static class ReferenceRestore
{
    /// <summary>Restores the projects in <paramref name="projects"/> that were never restored.</summary>
    /// <param name="projects">The full paths of the project files.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>A task that completes when every restore has ended.</returns>
    internal static async Task RunAsync(IEnumerable<string> projects, CancellationToken cancellationToken)
    {
        string dotnet = Environment.ProcessPath ?? "dotnet";
        foreach (string project in LocatedRestore.Unrestored(projects, File.Exists))
        {
            var start = new ProcessStartInfo(dotnet) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (string argument in LocatedRestore.Arguments(project))
            {
                start.ArgumentList.Add(argument);
            }

            using Process restore = Process.Start(start) ?? throw new InvalidOperationException($"could not start {dotnet}");
            Task<string> output = restore.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> error = restore.StandardError.ReadToEndAsync(cancellationToken);
            await restore.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (restore.ExitCode != 0)
            {
                await Console.Error.WriteLineAsync($"located-types: restoring {project} (references only) failed with exit code {restore.ExitCode}:\n{await output.ConfigureAwait(false)}{await error.ConfigureAwait(false)}").ConfigureAwait(false);
            }
        }
    }
}
