// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;

namespace Denice.LocatedTypes;

/// <summary>
/// Loads the given projects for one target OS (the <c>DenicePlatformRid</c> the build uses to choose each OS's projects
/// and files) and reads every registration in their registration files (<see cref="LocatedRegistrations.IsRegistrationFile"/>:
/// <c>Registration.cs</c> and <c>PlatformServices.cs</c>; a registration anywhere else is not read) with
/// <see cref="LocatedRegistrations"/>, as <see cref="Fact"/>s. The
/// projects are evaluated in a configuration of their own (<see cref="Configuration"/>), so the design-time builds write
/// their intermediate files apart from every real build's, and as a source-only load (<see cref="SourceOnlyLoad"/>), so a
/// per-OS project loads for its OS on every machine, whichever OS's native payloads the machine has restored. A project
/// with no registration call in its registration files is never compiled. A per-OS project is not for another OS: its load
/// for that OS fails with eng/desktop-native.targets' RID check (<see cref="NotThisOs"/>), and the projects that depend on
/// it are not for that OS either; none of them is read for it. Any other project is expected to load for the OS: a load
/// the workspace reports as failed, or registration files that do not bind (a reference that does not resolve, or a
/// registration call that binds to nothing, as in a project never restored), is an unresolved load, even when another OS
/// loads the project, so no registration is ever silently missing.
/// </summary>
internal static partial class ProjectScan
{
    /// <summary>The configuration the pass evaluates the projects in.</summary>
    internal const string Configuration = "DeniceLocated";

    /// <summary>
    /// The property the pass sets to <c>true</c> on every project it loads: the load only reads source, so
    /// eng/desktop-native.targets does not require the OS's pinned native payloads (a CI runner restores only its own OS's).
    /// </summary>
    internal const string SourceOnlyLoad = "DeniceSourceOnlyLoad";

    /// <summary>The kind of a fact that says whether a project loaded (<see cref="Fact.Kind"/>).</summary>
    internal const string Load = "load";

    /// <summary>
    /// The mark of the one expected load failure: eng/desktop-native.targets' RID check, failing a per-OS project loaded
    /// for another OS. Its error text ends with this mark.
    /// </summary>
    internal const string NotThisOs = "(DeniceNotThisOs)";

    // How many of a project's binding errors the pass names.
    private const int FirstErrors = 3;

    // The compiler errors of a reference that does not resolve: a metadata file not found (CS0006), a type defined in an
    // assembly not referenced (CS0012), a namespace or type not found (CS0234, CS0246), a missing assembly reference in a
    // using alias or attribute (CS0400).
    private static readonly HashSet<string> UnresolvedReferenceErrors = new(StringComparer.Ordinal) { "CS0006", "CS0012", "CS0234", "CS0246", "CS0400" };

    /// <summary>
    /// Reads what every project in <paramref name="projects"/> locates when built for <paramref name="rid"/>.
    /// </summary>
    /// <param name="projects">The full paths of the project files.</param>
    /// <param name="rid">The target runtime identifier.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The facts.</returns>
    internal static async Task<IReadOnlyCollection<Fact>> FactsAsync(IReadOnlySet<string> projects, string rid, CancellationToken cancellationToken)
    {
        Dictionary<string, string> properties = SourceOnlyProperties(rid);
        properties["Configuration"] = Configuration;

        var facts = new ConcurrentBag<Fact>();
        var failed = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        var notThisOs = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        using MSBuildWorkspace workspace = MSBuildWorkspace.Create(properties);
        using IDisposable failures = workspace.RegisterWorkspaceFailedHandler(failure =>
        {
            if (failure.Diagnostic.Kind == WorkspaceDiagnosticKind.Failure)
            {
                string message = failure.Diagnostic.Message;
                string site = ProjectFileIn().Match(message) is { Success: true } match ? match.Groups["path"].Value : message;
                if (message.Contains(NotThisOs, StringComparison.Ordinal))
                {
                    notThisOs.TryAdd(site, 0);
                    return;
                }

                failed.TryAdd(site, 0);
                facts.Add(new Fact("-", site, Load, $"{rid}: {message}", Resolved: false));
            }
        });

        // Opening a project opens the projects it references too; the filter runs as each project comes up, so a project
        // already opened that way is not opened again.
        foreach (string project in projects.Order(StringComparer.Ordinal).Where(project => !IsLoaded(workspace, project)))
        {
            _ = await workspace.OpenProjectAsync(project, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        Solution solution = workspace.CurrentSolution;
        HashSet<string> notForThisOs = NotForThisOs(solution, notThisOs.Keys);
        foreach (Project project in solution.Projects.Where(loaded => loaded.FilePath is { } path && projects.Contains(path) && !notForThisOs.Contains(path)))
        {
            // A project whose load failed on this OS is in the workspace all the same, with what it could read; so is one
            // whose registration files do not bind (a reference that does not resolve, as in a project never restored, where
            // every registration call silently reads as no registration). Neither is loaded for this OS.
            (IReadOnlyList<Fact> found, string? unbound) = await ProjectFactsAsync(project, cancellationToken).ConfigureAwait(false);
            if (unbound is not null)
            {
                facts.Add(new Fact("-", project.FilePath!, Load, $"{rid}: its registration files do not bind: {unbound}", Resolved: false));
            }
            else if (!failed.ContainsKey(project.FilePath!))
            {
                facts.Add(new Fact("-", project.FilePath!, Load, rid, Resolved: true));
            }

            foreach (Fact fact in found)
            {
                facts.Add(fact);
            }
        }

        return facts;
    }

    /// <summary>
    /// Gets the global properties of a source-only load for <paramref name="rid"/>, which the pass's restore
    /// (<see cref="RestoreAsync"/>) and its load share, so the load reads the restore output the restore wrote. The
    /// intermediate folder is one of the load's own per target RID (<c>obj/located/&lt;rid&gt;/</c>, relative to each
    /// project): its restore output (no native payload packages, eng/desktop-native.targets) never replaces the build's, and
    /// the loads for the target OSes, which run at once, never write the same intermediate file. It is a global property, so
    /// it applies to every project whatever Directory.Build.props it has (eng/release-probe has its own, which imports none
    /// of the repository's).
    /// </summary>
    /// <param name="rid">The target runtime identifier.</param>
    /// <returns>The properties.</returns>
    internal static Dictionary<string, string> SourceOnlyProperties(string rid) => new(StringComparer.Ordinal)
    {
        ["DenicePlatformRid"] = rid,
        [SourceOnlyLoad] = "true",
        ["BaseIntermediateOutputPath"] = $"obj/located/{rid}/",
    };

    /// <summary>
    /// Restores every project the pass loads, once per target OS, with the same global properties as the load
    /// (<see cref="SourceOnlyProperties"/>), so a build that restored only some projects (a build of one project) still has
    /// every project restored for the pass, and the source-only restore and intermediate output (each project's
    /// <c>obj/located/&lt;rid&gt;/</c>, <see cref="SourceOnlyProperties"/>) never replaces the build's own. It writes a solution of exactly <paramref name="projects"/> to
    /// <paramref name="solution"/> and restores it for every one of <paramref name="rids"/> with the <c>dotnet</c> host the
    /// pass runs under.
    /// </summary>
    /// <param name="projects">The full paths of the project files.</param>
    /// <param name="rids">The target runtime identifiers.</param>
    /// <param name="solution">The solution file to write.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns><see langword="null"/> when every restore succeeded; otherwise why one failed, with its output.</returns>
    internal static async Task<string?> RestoreAsync(IReadOnlyCollection<string> projects, IReadOnlyList<string> rids, string solution, CancellationToken cancellationToken)
    {
        string full = Path.GetFullPath(solution);
        string folder = Path.GetDirectoryName(full)!;
        Directory.CreateDirectory(folder);
        string text = "<Solution>\n"
            + string.Concat(projects.Order(StringComparer.Ordinal).Select(project => $"  <Project Path=\"{SecurityElement.Escape(Path.GetRelativePath(folder, project))}\" />\n"))
            + "</Solution>\n";
        if (!File.Exists(full) || !string.Equals(await File.ReadAllTextAsync(full, cancellationToken).ConfigureAwait(false), text, StringComparison.Ordinal))
        {
            await File.WriteAllTextAsync(full, text, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        }

        foreach (string rid in rids)
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };

            // One project at a time (--disable-parallel): restored in parallel, a project referenced by another in the
            // solution sometimes had its nuget.g.props written twice at once ("The file ... already exists"; 2 of 30
            // restores of a two-project fixture on macOS, 0 of 50 with the option).
            foreach (string argument in new[] { "restore", full, "-nologo", "-v", "q", "--disable-parallel" }
                .Concat(SourceOnlyProperties(rid).Select(property => $"-p:{property.Key}={property.Value}")))
            {
                start.ArgumentList.Add(argument);
            }

            using Process restore = Process.Start(start)!;
            Task<string> output = restore.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> error = restore.StandardError.ReadToEndAsync(cancellationToken);
            await restore.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (restore.ExitCode != 0)
            {
                return $"the source-only restore for {rid} failed (exit code {restore.ExitCode}): {await output.ConfigureAwait(false)}{await error.ConfigureAwait(false)}";
            }
        }

        return null;
    }

    [GeneratedRegex("'(?<path>[^']+\\.csproj)'", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ProjectFileIn();

    // The per-OS projects for another OS, and every project that depends on one: none of them is for this OS.
    private static HashSet<string> NotForThisOs(Solution solution, ICollection<string> otherOs)
    {
        ProjectDependencyGraph graph = solution.GetProjectDependencyGraph();
        var notForThisOs = new HashSet<string>(otherOs, StringComparer.Ordinal);
        foreach (Project other in solution.Projects.Where(loaded => loaded.FilePath is { } path && otherOs.Contains(path)))
        {
            notForThisOs.UnionWith(graph.GetProjectsThatTransitivelyDependOnThisProject(other.Id).Select(id => solution.GetProject(id)?.FilePath).OfType<string>());
        }

        return notForThisOs;
    }

    private static bool IsLoaded(Workspace workspace, string project) =>
        workspace.CurrentSolution.Projects.Any(loaded => string.Equals(loaded.FilePath, project, StringComparison.Ordinal));

    // The facts of the project's registration files, and why they do not bind, if they do not: the first errors of a
    // reference that does not resolve, and the registration calls that bind to nothing.
    private static async Task<(IReadOnlyList<Fact> Facts, string? Unbound)> ProjectFactsAsync(Project project, CancellationToken cancellationToken)
    {
        var trees = new List<SyntaxTree>();
        foreach (Document document in project.Documents.Where(document => LocatedRegistrations.IsRegistrationFile(document.FilePath)))
        {
            if (await document.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false) is { } tree
                && (await tree.GetRootAsync(cancellationToken).ConfigureAwait(false)).DescendantNodes().Any(LocatedRegistrations.IsCandidate))
            {
                trees.Add(tree);
            }
        }

        var facts = new List<Fact>();
        if (trees.Count == 0)
        {
            return (facts, null);
        }

        if (await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false) is not { } compilation)
        {
            return (facts, "the project has no compilation");
        }

        var unbound = new List<string>();
        string assembly = project.AssemblyName;
        foreach (SyntaxTree tree in trees)
        {
            SemanticModel model = compilation.GetSemanticModel(tree);
            unbound.AddRange(model.GetDiagnostics(cancellationToken: cancellationToken)
                .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && UnresolvedReferenceErrors.Contains(diagnostic.Id))
                .Select(diagnostic => diagnostic.ToString()));
            unbound.AddRange((await tree.GetRootAsync(cancellationToken).ConfigureAwait(false)).DescendantNodes()
                .Where(node => LocatedRegistrations.IsCandidate(node) && model.GetSymbolInfo(node, cancellationToken).Symbol is null)
                .Select(node => $"{ServiceScan.SiteOf(node.GetLocation())}: the call {node} binds to nothing"));
            foreach (LocatedRegistration registration in LocatedRegistrations.In(tree, model, cancellationToken))
            {
                string site = ServiceScan.SiteOf(registration.Site);
                Fact located = Named(assembly, site, "located", registration.Located);
                facts.Add(located);
                if (registration.Implementation is { } made)
                {
                    facts.Add(Named(assembly, site, "implementation", made));
                }
                else if (located.Resolved)
                {
                    facts.Add(new Fact(assembly, site, "other", $"{located.Text}: {registration.NoImplementation}", Resolved: true));
                }
            }
        }

        return (facts, unbound.Count == 0 ? null : string.Join("; ", unbound.Distinct(StringComparer.Ordinal).Take(FirstErrors)));
    }

    // A source location as the file, relative to the repository root, and line.
    // The fact naming the type, or the unresolved fact saying why it has no name.
    private static Fact Named(string assembly, string site, string kind, ITypeSymbol type)
    {
        string? name = LocatedRegistrations.NameOf(type, out string? whyNot);
        return name is null
            ? new Fact(assembly, site, kind, $"{type.ToDisplayString()} {whyNot}", Resolved: false)
            : new Fact(assembly, site, kind, name, Resolved: true);
    }
}
