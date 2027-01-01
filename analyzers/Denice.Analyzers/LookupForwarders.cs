// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// Which type parameters reach the lookup (<see cref="LookupMembers.LookedUpType"/>): a type parameter of a method or of a
/// type is a forwarded one when the lookup is asked for it, or when it is passed as the type argument of another forwarded
/// type parameter, to any depth (a fixed point over a set of member uses). Where a member is used with a concrete type
/// argument for a forwarded type parameter (a generic method called with it, or a member of a generic type constructed with
/// it), that type is asked of the lookup there. Type parameters are named by <see cref="Id"/>, a text that is the same
/// whether the symbol comes from source or from a referenced assembly, so the build's located-types pass, which sees every
/// project, finds them across assemblies and writes them into the binary categories file, and each compilation checks the
/// uses of another assembly's forwarders (<see cref="BinaryCategories.Forwarded"/>). This is the one place that decides it.
/// </summary>
internal static class LookupForwarders
{
    /// <summary>
    /// Gets the name of a type parameter: its declaring method's or type's documentation id, then <c>#</c> and its ordinal,
    /// with every comma written as a semicolon, so it fits the categories file's one-line lists.
    /// </summary>
    /// <param name="parameter">The type parameter.</param>
    /// <returns>The name, or <see langword="null"/> when its declaring symbol has no documentation id.</returns>
    internal static string? Id(ITypeParameterSymbol parameter)
    {
        ISymbol? declaring = parameter.TypeParameterKind == TypeParameterKind.Method
            ? parameter.DeclaringMethod?.OriginalDefinition
            : parameter.DeclaringType?.OriginalDefinition;
        string? id = declaring is null ? null : DocumentationCommentId.CreateDeclarationId(declaring);
        return id is null ? null : $"{id.Replace(',', ';')}#{parameter.Ordinal}";
    }

    /// <summary>
    /// Gets a value indicating whether a use of <paramref name="member"/> can pass a type to the lookup: it is a lookup, a
    /// generic method, or a member of a generic type (or of a type nested in one).
    /// </summary>
    /// <param name="member">The used member.</param>
    /// <returns><see langword="true"/> when the use may pass a type on.</returns>
    internal static bool MayPass(ISymbol member) =>
        LookupMembers.LookedUpType(member) is not null
        || member is IMethodSymbol { IsGenericMethod: true }
        || ContainingTypes(member).Any(type => type.TypeArguments.Length > 0);

    /// <summary>
    /// Finds every forwarded type parameter: <paramref name="known"/>, and each one the uses pass to the lookup or to a
    /// forwarded type parameter, to a fixed point; a lookup's own type parameter is the lookup, never a forwarder.
    /// </summary>
    /// <param name="uses">The used members.</param>
    /// <param name="known">The forwarded type parameters already known (another assembly's).</param>
    /// <returns>The forwarded type parameters' names.</returns>
    internal static HashSet<string> Find(IReadOnlyCollection<ISymbol> uses, IEnumerable<string> known)
    {
        var forwarded = new HashSet<string>(known, StringComparer.Ordinal);
        bool changed = true;
        while (changed)
        {
            List<string> found = uses
                .SelectMany(use => Passed(use, forwarded))
                .OfType<ITypeParameterSymbol>()
                .Where(parameter => !OfALookup(parameter))
                .Select(Id)
                .OfType<string>()
                .ToList();
            changed = false;
            foreach (string id in found)
            {
                changed |= forwarded.Add(id);
            }
        }

        return forwarded;
    }

    /// <summary>
    /// Gets the types a use of <paramref name="member"/> passes to the lookup: a lookup's own <c>T</c>, and the type
    /// argument given for each forwarded type parameter of the member's method or of its containing types.
    /// </summary>
    /// <param name="member">The used member, as constructed at the use.</param>
    /// <param name="forwarded">The forwarded type parameters' names.</param>
    /// <returns>The types, some of which may be type parameters themselves.</returns>
    internal static IReadOnlyList<ITypeSymbol> Passed(ISymbol member, HashSet<string> forwarded)
    {
        if (LookupMembers.LookedUpType(member) is { } asked)
        {
            return [asked];
        }

        var passed = new List<ITypeSymbol>();
        if (member is IMethodSymbol { IsGenericMethod: true } method)
        {
            passed.AddRange(ForwardedArguments(method.OriginalDefinition.TypeParameters, method.TypeArguments, forwarded));
        }

        foreach (INamedTypeSymbol type in ContainingTypes(member))
        {
            passed.AddRange(ForwardedArguments(type.OriginalDefinition.TypeParameters, type.TypeArguments, forwarded));
        }

        return passed;
    }

    // Whether the type parameter is a lookup's own T (ServiceLookup.Get<T> forwards it to IServiceLookup.Resolve<T>): the
    // lookup is asked for it where it is called, so it is a lookup, not a forwarder.
    private static bool OfALookup(ITypeParameterSymbol parameter) =>
        parameter.DeclaringMethod is { } method && LookupMembers.LookedUpType(method.OriginalDefinition) is not null;

    private static IEnumerable<ITypeSymbol> ForwardedArguments(IReadOnlyList<ITypeParameterSymbol> parameters, IReadOnlyList<ITypeSymbol> arguments, HashSet<string> forwarded) =>
        parameters
            .Where(parameter => Id(parameter) is { } id && forwarded.Contains(id) && parameter.Ordinal < arguments.Count)
            .Select(parameter => arguments[parameter.Ordinal]);

    private static IEnumerable<INamedTypeSymbol> ContainingTypes(ISymbol member)
    {
        for (INamedTypeSymbol? type = member.ContainingType; type is not null; type = type.ContainingType)
        {
            yield return type;
        }
    }
}
