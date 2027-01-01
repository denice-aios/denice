// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Denice.LocatedTypes;

/// <summary>
/// Finds, over every given project of one target OS together, the type parameters that reach the lookup
/// (<see cref="LookupForwarders"/>), so a compilation can check a use of another assembly's generic method or type with a
/// concrete type argument. Only files that declare a type parameter are read: a type parameter is passed on only inside a
/// declaration that has it. The lookup's own assembly (Denice.Composition) is the lookup and is not read. Each forwarded
/// type parameter is a fact of its declaring assembly (kind <see cref="Kind"/>).
/// </summary>
internal static class ForwarderScan
{
    /// <summary>The kind of the fact that an assembly declares a type parameter that reaches the lookup.</summary>
    internal const string Kind = "forwards";

    /// <summary>Finds the forwarded type parameters the projects declare.</summary>
    /// <param name="projects">The loaded projects.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>One fact per forwarded type parameter, of its declaring assembly.</returns>
    internal static async Task<IReadOnlyList<Fact>> FactsAsync(IEnumerable<Project> projects, CancellationToken cancellationToken)
    {
        var uses = new List<ISymbol>();
        var declared = new Dictionary<string, string>(System.StringComparer.Ordinal);

        // The lookup's own assembly is the lookup, not a use of it.
        foreach (Project project in projects.Where(project => !string.Equals(project.AssemblyName, ServiceType.LookupAssemblyName, System.StringComparison.Ordinal)))
        {
            foreach (Document document in project.Documents)
            {
                if (await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false) is not { } root
                    || !root.DescendantNodes().OfType<TypeParameterSyntax>().Any()
                    || await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false) is not { } model)
                {
                    continue;
                }

                foreach (TypeParameterSyntax parameter in root.DescendantNodes().OfType<TypeParameterSyntax>())
                {
                    if (model.GetDeclaredSymbol(parameter, cancellationToken) is ITypeParameterSymbol symbol && LookupForwarders.Id(symbol) is { } id)
                    {
                        declared[id] = project.AssemblyName;
                    }
                }

                uses.AddRange(root.DescendantNodes()
                    .Select(node => model.GetOperation(node, cancellationToken))
                    .OfType<IOperation>()
                    .Select(operation => MemberUseScanner.Resolve(operation).Member)
                    .OfType<ISymbol>()
                    .Where(LookupForwarders.MayPass));
            }
        }

        HashSet<string> forwarded = LookupForwarders.Find(uses, []);
        return declared
            .Where(parameter => forwarded.Contains(parameter.Key))
            .Select(parameter => new Fact(parameter.Value, "-", Kind, parameter.Key, Resolved: true))
            .ToList();
    }
}
