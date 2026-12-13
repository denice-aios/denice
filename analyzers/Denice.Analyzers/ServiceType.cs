// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// What a service is (Tim: a service is anything we locate): a type that any project of the solution locates, that is, the
/// <c>T</c> of a <c>Registrar.Shared&lt;T&gt;</c> or <c>Registrar.Each&lt;T&gt;</c> call, or the class such a call's factory
/// makes with <c>new</c> (<see cref="LocatedRegistrations"/>). The build's located-types pass reads every project and
/// writes the names into the binary categories file (<see cref="BinaryCategories.Located"/>), so every compilation sees what
/// the whole solution locates, not only what it and its references do. A service is fetched with Get at the point of use, never stored in a field or a
/// static, and made only in its assembly's Register method. A type of the lookup's own assembly is never a service (it holds
/// the services). The rules that ask "is this a service" (DN0024, DN0044, DN0045) all ask here, so the answer is spelled
/// once. One instance answers for one compilation.
/// </summary>
internal sealed class ServiceType
{
    /// <summary>The prefix every Denice assembly name starts with. The single owner of this value for the service rules.</summary>
    internal const string DeniceAssemblyPrefix = "Denice";

    /// <summary>The assembly of the one central lookup, which holds the services and is exempt from every service rule.</summary>
    internal const string LookupAssemblyName = "Denice.Composition";

    /// <summary>The namespace of the lookup's types.</summary>
    internal const string LookupNamespace = "Denice.Composition";

    private readonly ImmutableHashSet<ITypeSymbol> located;

    private ServiceType(ImmutableHashSet<ITypeSymbol> located)
    {
        this.located = located;
    }

    /// <summary>
    /// Gets what a service is in <paramref name="compilation"/>: every type of it or its references whose metadata name the
    /// binary categories file lists as located.
    /// </summary>
    /// <param name="compilation">The compilation under analysis.</param>
    /// <param name="options">The compilation's analyzer options, which carry the binary categories file.</param>
    /// <param name="cancellationToken">The analysis cancellation token.</param>
    /// <returns>The answer for that compilation.</returns>
    internal static ServiceType Of(Compilation compilation, AnalyzerOptions options, CancellationToken cancellationToken)
    {
        ImmutableHashSet<ITypeSymbol>.Builder types = ImmutableHashSet.CreateBuilder<ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (string name in BinaryCategories.Read(options, cancellationToken).Located)
        {
            types.UnionWith(compilation.GetTypesByMetadataName(name));
        }

        return new ServiceType(types.ToImmutable());
    }

    /// <summary>
    /// Gets a value indicating whether <paramref name="assembly"/> is a Denice assembly other than the lookup's own.
    /// </summary>
    /// <param name="assembly">The assembly to test.</param>
    /// <returns><see langword="true"/> when the assembly's name starts with <c>Denice</c> and it is not the lookup.</returns>
    internal static bool IsDenice(IAssemblySymbol? assembly)
    {
        string? name = assembly?.Name;
        return name is not null
            && name.StartsWith(DeniceAssemblyPrefix, StringComparison.Ordinal)
            && !IsLookup(assembly);
    }

    /// <summary>
    /// Gets a value indicating whether <paramref name="type"/> is a class or struct declared in a Denice assembly, so the
    /// close walk of a static may look through its fields.
    /// </summary>
    /// <param name="type">The type to test.</param>
    /// <returns><see langword="true"/> when the type is a Denice class or struct.</returns>
    internal static bool IsDeniceClassOrStruct(ITypeSymbol type)
    {
        return type is INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct } named
            && IsDenice(named.ContainingAssembly);
    }

    /// <summary>
    /// Gets every instance field of <paramref name="type"/> that stores a value, including the hidden field behind an
    /// auto-property, but not a constant.
    /// </summary>
    /// <param name="type">The type whose fields to list.</param>
    /// <returns>The storing instance fields.</returns>
    internal static IEnumerable<IFieldSymbol> StoringInstanceFields(INamedTypeSymbol type)
    {
        return type.GetMembers().OfType<IFieldSymbol>().Where(field => !field.IsStatic && !field.IsConst);
    }

    /// <summary>
    /// Gets a value indicating whether <paramref name="type"/> itself is a service type (not looking inside it): a located
    /// type outside the lookup's own assembly.
    /// </summary>
    /// <param name="type">The type to test.</param>
    /// <returns><see langword="true"/> when the type is a service type.</returns>
    internal bool Is(INamedTypeSymbol type)
    {
        return located.Contains(type.OriginalDefinition) && !IsLookup(type.ContainingAssembly);
    }

    /// <summary>
    /// Gets a value indicating whether a service type appears anywhere in <paramref name="type"/>'s tree: the type itself,
    /// a generic argument, an array element or a pointer target (<c>Func&lt;IFoo&gt;</c>, <c>List&lt;Foo&gt;</c>).
    /// </summary>
    /// <param name="type">The type to test.</param>
    /// <returns><see langword="true"/> when the tree holds a service type.</returns>
    internal bool InTree(ITypeSymbol? type) => TypeTree.Any(type, Is);

    /// <summary>
    /// Gets a value indicating whether <paramref name="type"/> is a located class or struct: the class whose objects are made
    /// only in its assembly's <c>Register</c> method.
    /// </summary>
    /// <param name="type">The type to test.</param>
    /// <returns><see langword="true"/> when the type is a service class.</returns>
    internal bool IsServiceClass(INamedTypeSymbol type)
    {
        return type.TypeKind is TypeKind.Class or TypeKind.Struct && Is(type);
    }

    /// <summary>
    /// Gets a value indicating whether a service type is held anywhere inside <paramref name="type"/>: in its own tree, or,
    /// for a Denice class or struct in that tree, in the tree of any of its instance fields, all the way down (Tim's "close":
    /// the rule looks through the fields of what a static holds). Cycles are walked once.
    /// </summary>
    /// <param name="type">The type to look inside.</param>
    /// <returns><see langword="true"/> when a service type is held somewhere inside.</returns>
    internal bool HeldInside(ITypeSymbol? type)
    {
        return HeldInside(type, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));
    }

    private static bool IsLookup(IAssemblySymbol? assembly) =>
        string.Equals(assembly?.Name, LookupAssemblyName, StringComparison.Ordinal);

    private bool HeldInside(ITypeSymbol? type, HashSet<ITypeSymbol> visited)
    {
        if (type is null || !visited.Add(type))
        {
            return false;
        }

        if (InTree(type))
        {
            return true;
        }

        IEnumerable<ITypeSymbol> parts = type switch
        {
            INamedTypeSymbol named => named.TypeArguments.Prepend(named),
            IArrayTypeSymbol array => [array.ElementType],
            IPointerTypeSymbol pointer => [pointer.PointedAtType],
            _ => [],
        };

        foreach (ITypeSymbol part in parts)
        {
            if (!ReferenceEquals(part, type) && HeldInside(part, visited))
            {
                return true;
            }

            if (part is INamedTypeSymbol named && IsDeniceClassOrStruct(named)
                && StoringInstanceFields(named).Any(field => HeldInside(field.Type, visited)))
            {
                return true;
            }
        }

        return false;
    }
}
