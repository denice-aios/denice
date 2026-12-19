// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Denice.Analyzers;

/// <summary>
/// Which projects the located-types pass (eng/located-types) restores before it reads them, and how. A build that restores
/// only some of the solution (a single-project publish of the GPU fixtures, the label-run proofs) leaves the other OSes'
/// projects with no restore output, so their registrations could not be read. The pass restores exactly those projects, the
/// ones with no assets file yet (<see cref="Unrestored"/>), and never a project a real build already restored. It restores
/// each one alone (<c>--no-dependencies</c>), so no referenced project's restore output is rewritten either, and with
/// <see cref="ReferencesOnlyProperty"/> set, so eng/desktop-native.targets leaves out the native payload packages (the CEF
/// runtimes, Skia's Linux natives, ANGLE): reading registrations needs only reference assemblies. The pass's design-time
/// load sets the same property, so what it reads matches what this restore wrote. This is the one place that decides it,
/// so the tests can check the decision without running a restore.
/// </summary>
internal static class LocatedRestore
{
    /// <summary>The property that makes eng/desktop-native.targets restore references only, with no native payload.</summary>
    internal const string ReferencesOnlyProperty = "DeniceRestoreReferencesOnly";

    /// <summary>
    /// Gets the restore output whose absence means <paramref name="project"/> was never restored: its
    /// <c>obj/project.assets.json</c>.
    /// </summary>
    /// <param name="project">The full path of the project file.</param>
    /// <returns>The full path of the project's assets file.</returns>
    internal static string AssetsFile(string project) =>
        Path.Combine(Path.GetDirectoryName(project) ?? string.Empty, "obj", "project.assets.json");

    /// <summary>
    /// Gets the projects in <paramref name="projects"/> with no restore output yet, in ordinal order: the only ones the
    /// pass restores.
    /// </summary>
    /// <param name="projects">The full paths of the project files.</param>
    /// <param name="fileExists">Tells whether a file exists.</param>
    /// <returns>The projects to restore.</returns>
    internal static IReadOnlyList<string> Unrestored(IEnumerable<string> projects, Func<string, bool> fileExists) =>
        projects.Where(project => !fileExists(AssetsFile(project))).OrderBy(project => project, StringComparer.Ordinal).ToList();

    /// <summary>Gets the <c>dotnet</c> arguments that restore <paramref name="project"/> alone, references only.</summary>
    /// <param name="project">The full path of the project file.</param>
    /// <returns>The arguments.</returns>
    internal static IReadOnlyList<string> Arguments(string project) =>
        new[] { "restore", project, "--no-dependencies", $"-p:{ReferencesOnlyProperty}=true", "-nologo", "-v", "q" };
}
