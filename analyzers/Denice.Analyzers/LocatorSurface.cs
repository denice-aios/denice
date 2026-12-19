// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// The service locator's fixed shape, spelled once for DN0120, after Landorphan's <c>IocServiceLocator</c>: what
/// <c>Denice.Composition</c> may make public, which assemblies its <c>InternalsVisibleTo</c> may name, the locator's lookup
/// interface (<c>IServiceLookup</c>) and management interface (<c>IServiceLookupManager</c>) that the static
/// <c>ServiceLookup</c> methods forward through, and what the locator's implementation is: a class of
/// <c>Denice.Composition</c> that implements <c>IServiceLookup</c>. Every type is matched by namespace, name AND the
/// lookup's own assembly, so a same-named type elsewhere is never the locator.
/// </summary>
internal static class LocatorSurface
{
    /// <summary>The lookup interface's name: the only way code gets a service.</summary>
    internal const string LookupInterfaceName = "IServiceLookup";

    /// <summary>The management interface's name: starting the locator.</summary>
    internal const string ManagerInterfaceName = "IServiceLookupManager";

    /// <summary>The static class whose public methods forward through the two interfaces.</summary>
    internal const string ForwardsTypeName = "ServiceLookup";

    /// <summary>The lookup interface's get, named as Landorphan's <c>IIocServiceLocator.Resolve&lt;T&gt;()</c>.</summary>
    internal const string ResolveMethodName = "Resolve";

    /// <summary>The static property that hands out the process's locator, as the lookup interface.</summary>
    internal const string InstancePropertyName = "Instance";

    /// <summary>
    /// The whole public surface of <c>Denice.Composition</c>, by documentation ID: every type and every member a caller in
    /// another assembly can see (public, protected or protected internal, on a public type). Anything else visible is a
    /// build error, so adding to the surface is a change to this list, made on purpose.
    /// </summary>
    internal static readonly ImmutableHashSet<string> PublicSurface = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "T:Denice.Composition.Registrar",
        "M:Denice.Composition.Registrar.Shared``1(System.Func{Denice.Composition.Resolver,``0})",
        "M:Denice.Composition.Registrar.Each``1(System.Func{Denice.Composition.Resolver,``0})",
        "M:Denice.Composition.Registrar.Add``1(``0)",
        "M:Denice.Composition.Registrar.AddItem(System.Type,System.Object)",
        "M:Denice.Composition.Registrar.Add(System.Type,System.Func{Denice.Composition.Resolver,System.Object},System.Boolean)",
        "T:Denice.Composition.Resolver",
        "M:Denice.Composition.Resolver.Get``1",
        "M:Denice.Composition.Resolver.All``1",
        "M:Denice.Composition.Resolver.ResolveAll(System.Type)",
        "M:Denice.Composition.Resolver.Resolve(System.Type)",
        "T:Denice.Composition.IServiceLookup",
        "M:Denice.Composition.IServiceLookup.Resolve``1",
        "M:Denice.Composition.IServiceLookup.ResolveAll``1",
        "T:Denice.Composition.IServiceLookupManager",
        "M:Denice.Composition.IServiceLookupManager.Start(System.Action{Denice.Composition.Registrar})",
        "T:Denice.Composition.ServiceLookup",
        "P:Denice.Composition.ServiceLookup.Instance",
        "M:Denice.Composition.ServiceLookup.Start(System.Action{Denice.Composition.Registrar})",
        "M:Denice.Composition.ServiceLookup.Get``1",
        "M:Denice.Composition.ServiceLookup.All``1",
        "T:Denice.Composition.ServiceRegistrationException",
        "M:Denice.Composition.ServiceRegistrationException.#ctor",
        "M:Denice.Composition.ServiceRegistrationException.#ctor(System.String)",
        "M:Denice.Composition.ServiceRegistrationException.#ctor(System.String,System.Exception)",
        "P:Denice.Composition.ServiceRegistrationException.Problems",
        "T:Denice.Composition.AllocationFreeAttribute",
        "M:Denice.Composition.AllocationFreeAttribute.#ctor");

    /// <summary>
    /// Each public static method of <c>ServiceLookup</c>, by name, and the interface member, by name, it forwards to: the
    /// statics keep the names every call site uses, the interfaces take Landorphan's.
    /// </summary>
    internal static readonly ImmutableDictionary<string, string> Forwards = ImmutableDictionary.CreateRange(
        StringComparer.Ordinal,
        [
            new KeyValuePair<string, string>("Get", ResolveMethodName),
            new KeyValuePair<string, string>("All", "ResolveAll"),
            new KeyValuePair<string, string>("Start", "Start"),
        ]);

    /// <summary>The only assemblies <c>Denice.Composition</c> may grant its internals to: the tests and the test helpers.</summary>
    internal static readonly ImmutableHashSet<string> InternalsGrantees = ImmutableHashSet.Create(
        StringComparer.Ordinal, "Denice.Tests", TestAssembly.TestHelpersName);

    /// <summary>
    /// Gets a value indicating whether <paramref name="type"/> is the lookup's own type named <paramref name="name"/>.
    /// </summary>
    /// <param name="type">The type to test.</param>
    /// <param name="name">The simple name it must have.</param>
    /// <returns><see langword="true"/> when the type is that lookup type.</returns>
    internal static bool IsLookupType(INamedTypeSymbol? type, string name) =>
        WellKnownType.IsInAssembly(type, KnownNamespaces.DeniceComposition, name, ServiceType.LookupAssemblyName);

    /// <summary>
    /// Gets a value indicating whether <paramref name="type"/> is the locator's implementation: a class of the lookup's own
    /// assembly that implements the lookup interface.
    /// </summary>
    /// <param name="type">The type to test.</param>
    /// <returns><see langword="true"/> when the type implements the locator.</returns>
    internal static bool IsImplementation(INamedTypeSymbol type) =>
        type.TypeKind == TypeKind.Class
        && string.Equals(type.ContainingAssembly?.Name, ServiceType.LookupAssemblyName, StringComparison.Ordinal)
        && type.AllInterfaces.Any(face => IsLookupType(face, LookupInterfaceName));

    /// <summary>
    /// Gets a value indicating whether <paramref name="type"/> is one of the locator's interfaces: an interface of the
    /// lookup's own assembly. Code may hold the locator only as one of them and never cast past it.
    /// </summary>
    /// <param name="type">The type to test.</param>
    /// <returns><see langword="true"/> when the type is a locator interface.</returns>
    internal static bool IsLocatorInterface(ITypeSymbol? type) =>
        type is INamedTypeSymbol { TypeKind: TypeKind.Interface } named
        && string.Equals(named.ContainingAssembly?.Name, ServiceType.LookupAssemblyName, StringComparison.Ordinal);

    /// <summary>
    /// Gets a value indicating whether a caller in another assembly can see <paramref name="symbol"/>: it is public,
    /// protected or protected internal, and so is every type containing it.
    /// </summary>
    /// <param name="symbol">The type or member to test.</param>
    /// <returns><see langword="true"/> when the symbol is part of the assembly's public surface.</returns>
    internal static bool IsVisibleOutside(ISymbol symbol)
    {
        for (ISymbol? current = symbol; current is not null and not INamespaceSymbol; current = current.ContainingSymbol)
        {
            if (current.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal))
            {
                return false;
            }
        }

        return true;
    }
}
