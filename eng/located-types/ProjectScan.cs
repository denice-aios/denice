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
/// <see cref="LocatedRegistrations"/>, as <see cref="Fact"/>s. A project with no source file, or whose registrar does not
/// resolve (one not restored), and a call in a registration file that does not bind, give an unresolved fact that it could
/// not be read, never a shorter list. The
/// pass also finds, over all the projects together, the type parameters that reach the lookup (<see cref="ForwarderScan"/>). The
/// projects are evaluated in a configuration of their own (<see cref="Configuration"/>), so the design-time builds write
/// their intermediate files apart from every real build's, and with references only (<see cref="LocatedRestore.ReferencesOnlyProperty"/>),
/// as <see cref="ReferenceRestore"/> restores a project the build did not. A project with no registration call in its registration files
/// is never compiled.
/// </summary>
internal static partial class ProjectScan
{
    /// <summary>The configuration the pass evaluates the projects in.</summary>
    internal const string Configuration = "DeniceLocated";

    /// <summary>The kind of the fact naming a type a registration locates.</summary>
    internal const string Located = "located";

    /// <summary>The kind of the fact that a registration calls another <c>Register</c> on an OS: <c>rid:assembly</c>.</summary>
    internal const string Registers = "registers";

    /// <summary>The kind of the fact that <c>ServiceLookup.Start</c> is given the assembly's <c>Register</c> on an OS.</summary>
    internal const string Starts = "starts";

    /// <summary>The kind of the fact that a project was loaded for an OS.</summary>
    internal const string Load = "load";

    /// <summary>The kind of the fact that a project's registrations could be read for an OS (<see cref="LocatedRegistrations.CanRead"/>).</summary>
    internal const string Read = "read";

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
            [LocatedRestore.ReferencesOnlyProperty] = "true",
        };

        var facts = new ConcurrentBag<Fact>();
        using MSBuildWorkspace workspace = MSBuildWorkspace.Create(properties);
        using IDisposable failures = workspace.RegisterWorkspaceFailedHandler(failure =>
        {
            if (failure.Diagnostic.Kind == WorkspaceDiagnosticKind.Failure)
            {
                string message = failure.Diagnostic.Message;
                string site = ProjectFileIn().Match(message) is { Success: true } match ? match.Groups["path"].Value : message;
                facts.Add(new Fact("-", site, Load, $"{rid}: {message}", Resolved: false));
            }
        });

        // Opening a project opens the projects it references too; the filter runs as each project comes up, so a project
        // already opened that way is not opened again.
        foreach (string project in projects.Order(StringComparer.Ordinal).Where(project => !IsLoaded(workspace, project)))
        {
            _ = await workspace.OpenProjectAsync(project, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        List<Project> loaded = workspace.CurrentSolution.Projects.Where(project => project.FilePath is { } path && projects.Contains(path)).ToList();
        foreach (Project project in loaded)
        {
            facts.Add(new Fact("-", project.FilePath!, Load, rid, Resolved: true));
            foreach (Fact fact in await ProjectFactsAsync(project, rid, cancellationToken).ConfigureAwait(false))
            {
                facts.Add(fact);
            }
        }

        foreach (Fact fact in await ForwarderScan.FactsAsync(loaded, cancellationToken).ConfigureAwait(false))
        {
            facts.Add(fact);
        }

        return facts;
    }

    [GeneratedRegex("'(?<path>[^']+\\.csproj)'", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ProjectFileIn();

    private static bool IsLoaded(Workspace workspace, string project) =>
        workspace.CurrentSolution.Projects.Any(loaded => string.Equals(loaded.FilePath, project, StringComparison.Ordinal));

    private static async Task<IReadOnlyList<Fact>> ProjectFactsAsync(Project project, string rid, CancellationToken cancellationToken)
    {
        List<SyntaxTree> trees = await TreesAsync(
            project.Documents.Where(document => LocatedRegistrations.IsRegistrationFile(document.FilePath)),
            (tree, _) => tree.GetRoot(cancellationToken).DescendantNodes().Any(LocatedRegistrations.IsCandidate),
            cancellationToken).ConfigureAwait(false);

        // The files that may start the service lookup: the one whose Register is given to it is this OS's composition root.
        List<SyntaxTree> startTrees = await TreesAsync(project.Documents, (_, text) => LocatedRegistrations.MayStart(text), cancellationToken).ConfigureAwait(false);

        var facts = new List<Fact>();
        string assembly = project.AssemblyName;
        if (!project.Documents.Any())
        {
            facts.Add(Unread(project, rid, "its design-time build gave no source file"));
            return facts;
        }

        if (trees.Count == 0 && startTrees.Count == 0)
        {
            return facts;
        }

        if (await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false) is not { } compilation
            || !LocatedRegistrations.CanRead(compilation))
        {
            // A project with registration files must be read; one that only names ServiceLookup.Start without the lookup
            // (a build tool, an analyzer's text) starts nothing.
            if (trees.Count > 0)
            {
                facts.Add(Unread(project, rid, "Denice.Composition.Registrar does not resolve, so its registrations cannot be read (is it restored?)"));
            }

            return facts;
        }

        facts.Add(new Fact(assembly, project.FilePath!, Read, rid, Resolved: true));
        foreach (SyntaxTree tree in startTrees)
        {
            foreach ((Location site, string root) in LocatedRegistrations.StartsIn(tree, compilation.GetSemanticModel(tree), cancellationToken))
            {
                facts.Add(new Fact(root, SiteOf(site), Starts, rid, Resolved: true));
            }
        }

        foreach (SyntaxTree tree in trees)
        {
            facts.AddRange(TreeFacts(project, rid, tree, compilation.GetSemanticModel(tree), cancellationToken));
        }

        return facts;
    }

    // The syntax trees of the documents whose tree and text the filter accepts.
    private static async Task<List<SyntaxTree>> TreesAsync(IEnumerable<Document> documents, Func<SyntaxTree, string, bool> accepts, CancellationToken cancellationToken)
    {
        var trees = new List<SyntaxTree>();
        foreach (Document document in documents)
        {
            if (await document.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false) is { } tree
                && accepts(tree, (await tree.GetTextAsync(cancellationToken).ConfigureAwait(false)).ToString()))
            {
                trees.Add(tree);
            }
        }

        return trees;
    }

    // What one registration file says: the Register methods it calls, the calls that do not bind, and what it locates.
    private static IEnumerable<Fact> TreeFacts(Project project, string rid, SyntaxTree tree, SemanticModel model, CancellationToken cancellationToken)
    {
        string assembly = project.AssemblyName;
        foreach ((Location site, string called) in LocatedRegistrations.RegisterCallsIn(tree, model, cancellationToken))
        {
            yield return new Fact(assembly, SiteOf(site), Registers, $"{rid}:{called}", Resolved: true);
        }

        foreach ((Location unbound, CandidateReason reason, string? error) in LocatedRegistrations.Unbound(tree, model, cancellationToken))
        {
            yield return new Fact(assembly, SiteOf(unbound), Located, $"{rid}: the call does not bind ({reason}; {error ?? "no compiler error at the call"}; the project has {project.Documents.Count()} source files and {project.ProjectReferences.Count()} project and {project.MetadataReferences.Count} metadata references), so what it registers is unknown", Resolved: false);
        }

        foreach (LocatedRegistration registration in LocatedRegistrations.In(tree, model, cancellationToken))
        {
            string site = SiteOf(registration.Site);
            Fact located = Named(assembly, site, Located, registration.Located);
            yield return located;
            if (registration.Implementation is { } made)
            {
                yield return Named(assembly, site, "implementation", made);
            }
            else if (located.Resolved)
            {
                yield return new Fact(assembly, site, "other", $"{located.Text}: {registration.NoImplementation}", Resolved: true);
            }
        }
    }

    // A registration call's file, relative to the repository root, and line.
    private static string SiteOf(Location location)
    {
        FileLinePositionSpan span = location.GetLineSpan();
        return $"{System.IO.Path.GetRelativePath(Environment.CurrentDirectory, span.Path)}:{span.StartLinePosition.Line + 1}";
    }

    // The fact that the project's registrations could not be read for the OS, and why: what it locates is unknown, not none.
    private static Fact Unread(Project project, string rid, string why) =>
        new(project.AssemblyName, project.FilePath!, Read, $"{rid}: {why}", Resolved: false);

    // The fact naming the type, or the unresolved fact saying why it has no name.
    private static Fact Named(string assembly, string site, string kind, ITypeSymbol type)
    {
        string? name = LocatedRegistrations.NameOf(type, out string? whyNot);
        return name is null
            ? new Fact(assembly, site, kind, $"{type.ToDisplayString()} {whyNot}", Resolved: false)
            : new Fact(assembly, site, kind, name, Resolved: true);
    }
}
