// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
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
/// with no registration call in its registration files is never compiled. A project whose load fails for the OS (the
/// workspace reports a failure) is not loaded for it, even though the workspace keeps what it could read.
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
    /// Reads what every project in <paramref name="projects"/> locates when built for <paramref name="rid"/>.
    /// </summary>
    /// <param name="projects">The full paths of the project files.</param>
    /// <param name="rid">The target runtime identifier.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The facts.</returns>
    internal static async Task<IReadOnlyCollection<Fact>> FactsAsync(IReadOnlySet<string> projects, string rid, CancellationToken cancellationToken)
    {
        var properties = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Configuration"] = Configuration,
            ["DenicePlatformRid"] = rid,
            [SourceOnlyLoad] = "true",
        };

        var facts = new ConcurrentBag<Fact>();
        var failed = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        using MSBuildWorkspace workspace = MSBuildWorkspace.Create(properties);
        using IDisposable failures = workspace.RegisterWorkspaceFailedHandler(failure =>
        {
            if (failure.Diagnostic.Kind == WorkspaceDiagnosticKind.Failure)
            {
                string message = failure.Diagnostic.Message;
                string site = ProjectFileIn().Match(message) is { Success: true } match ? match.Groups["path"].Value : message;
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

        foreach (Project project in workspace.CurrentSolution.Projects.Where(loaded => loaded.FilePath is { } path && projects.Contains(path)))
        {
            // A project whose load failed on this OS is in the workspace all the same, with what it could read; it is not
            // loaded for this OS, so the failure stays unanswered unless another OS loads it.
            if (!failed.ContainsKey(project.FilePath!))
            {
                facts.Add(new Fact("-", project.FilePath!, Load, rid, Resolved: true));
            }

            foreach (Fact fact in await ProjectFactsAsync(project, cancellationToken).ConfigureAwait(false))
            {
                facts.Add(fact);
            }
        }

        return facts;
    }

    [GeneratedRegex("'(?<path>[^']+\\.csproj)'", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ProjectFileIn();

    private static bool IsLoaded(Workspace workspace, string project) =>
        workspace.CurrentSolution.Projects.Any(loaded => string.Equals(loaded.FilePath, project, StringComparison.Ordinal));

    private static async Task<IReadOnlyList<Fact>> ProjectFactsAsync(Project project, CancellationToken cancellationToken)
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
        if (trees.Count == 0 || await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false) is not { } compilation)
        {
            return facts;
        }

        string assembly = project.AssemblyName;
        foreach (SyntaxTree tree in trees)
        {
            SemanticModel model = compilation.GetSemanticModel(tree);
            foreach (LocatedRegistration registration in LocatedRegistrations.In(tree, model, cancellationToken))
            {
                FileLinePositionSpan span = registration.Site.GetLineSpan();
                string site = $"{System.IO.Path.GetRelativePath(Environment.CurrentDirectory, span.Path)}:{span.StartLinePosition.Line + 1}";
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

        return facts;
    }

    // The fact naming the type, or the unresolved fact saying why it has no name.
    private static Fact Named(string assembly, string site, string kind, ITypeSymbol type)
    {
        string? name = LocatedRegistrations.NameOf(type, out string? whyNot);
        return name is null
            ? new Fact(assembly, site, kind, $"{type.ToDisplayString()} {whyNot}", Resolved: false)
            : new Fact(assembly, site, kind, name, Resolved: true);
    }
}
