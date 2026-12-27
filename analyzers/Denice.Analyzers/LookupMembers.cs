// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// The service lookup's own members the rules key on, named once: <c>ServiceLookup.Start</c> and <c>ServiceLookup.Run</c>,
/// which start production (DN0017 pins both to <c>Program</c> in Denice.Runtime), and the two ways to get a service,
/// <c>ServiceLookup.Get&lt;T&gt;()</c> (a one-line forward to the locator's <c>IServiceLookup.Resolve&lt;T&gt;()</c>, which is
/// matched too, so a call through <c>ServiceLookup.Instance</c> is the same get) and a factory's <c>Resolver.Get&lt;T&gt;()</c>
/// (DN0042 bans a test getting the clock through any of them). Each lookup type
/// is matched by namespace, name AND the lookup's own assembly through <see cref="WellKnownType.IsInAssembly"/>, so a type
/// merely named <c>ServiceLookup</c> or <c>Resolver</c> elsewhere is never the lookup.
/// </summary>
internal static class LookupMembers
{
    /// <summary>
    /// The two methods that start production as a diagnostic message spells them, <c>ServiceLookup.Start</c> and
    /// <c>ServiceLookup.Run</c>, held next to <see cref="IsStart"/>, the predicate that decides them.
    /// </summary>
    internal const string StartDescription =
        ServiceLookupTypeName + "." + StartMethodName + " and " + ServiceLookupTypeName + "." + RunMethodName;

    // The lookup's process-wide entry type, Denice.Composition.ServiceLookup.
    private const string ServiceLookupTypeName = LocatorSurface.ForwardsTypeName;

    // The resolver a registration factory is handed, Denice.Composition.Resolver.
    private const string ResolverTypeName = "Resolver";

    private const string StartMethodName = "Start";

    // Starts production, runs the app and ends production when it returns.
    private const string RunMethodName = "Run";

    private const string GetMethodName = "Get";

    private const string AllMethodName = "All";

    /// <summary>
    /// Gets a value indicating whether <paramref name="member"/> starts production: <c>ServiceLookup.Start</c> or
    /// <c>ServiceLookup.Run</c>, called or captured.
    /// </summary>
    /// <param name="member">The referenced member.</param>
    /// <returns><see langword="true"/> when the member is the lookup's <c>Start</c> or <c>Run</c>.</returns>
    internal static bool IsStart(ISymbol member)
    {
        return member is IMethodSymbol { IsStatic: true, MethodKind: MethodKind.Ordinary } method
            && (string.Equals(method.Name, StartMethodName, StringComparison.Ordinal)
                || string.Equals(method.Name, RunMethodName, StringComparison.Ordinal))
            && LocatorSurface.IsLookupType(method.ContainingType, ServiceLookupTypeName);
    }

    /// <summary>
    /// The service type <paramref name="member"/> gets from the lookup when it is <c>ServiceLookup.Get&lt;T&gt;()</c>,
    /// <c>IServiceLookup.Resolve&lt;T&gt;()</c> or <c>Resolver.Get&lt;T&gt;()</c>, called or captured: the <c>T</c> it was given.
    /// Otherwise <see langword="null"/>.
    /// </summary>
    /// <param name="member">The referenced member.</param>
    /// <returns>The requested service type, or <see langword="null"/> when the member is not a lookup <c>Get</c>.</returns>
    internal static ITypeSymbol? RequestedType(ISymbol member)
    {
        return member is IMethodSymbol { MethodKind: MethodKind.Ordinary, TypeArguments.Length: 1 } method
            && (IsGet(method, ServiceLookupTypeName, GetMethodName)
                || IsGet(method, LocatorSurface.LookupInterfaceName, LocatorSurface.ResolveMethodName)
                || IsGet(method, ResolverTypeName, GetMethodName))
                ? method.TypeArguments[0]
                : null;
    }

    /// <summary>
    /// The service type <paramref name="member"/> asks the process-wide lookup for when it is
    /// <c>ServiceLookup.Get&lt;T&gt;()</c> or <c>ServiceLookup.All&lt;T&gt;()</c>, or the locator's
    /// <c>IServiceLookup.Resolve&lt;T&gt;()</c> or <c>IServiceLookup.ResolveAll&lt;T&gt;()</c> they forward to, called or
    /// captured: the <c>T</c> it was given. Otherwise <see langword="null"/>; a factory's <c>Resolver</c> is not the
    /// process-wide lookup.
    /// </summary>
    /// <param name="member">The referenced member.</param>
    /// <param name="isAll">Whether the member is <c>All</c> (or <c>ResolveAll</c>) rather than <c>Get</c> (or <c>Resolve</c>).</param>
    /// <returns>The requested service type, or <see langword="null"/>.</returns>
    internal static ITypeSymbol? ServiceLookupRequest(ISymbol member, out bool isAll)
    {
        isAll = member is IMethodSymbol { Name: AllMethodName or LocatorSurface.ResolveAllMethodName };
        return member is IMethodSymbol { MethodKind: MethodKind.Ordinary, TypeArguments.Length: 1 } method
            && (IsGet(method, ServiceLookupTypeName, GetMethodName)
                || IsGet(method, ServiceLookupTypeName, AllMethodName)
                || IsGet(method, LocatorSurface.LookupInterfaceName, LocatorSurface.ResolveMethodName)
                || IsGet(method, LocatorSurface.LookupInterfaceName, LocatorSurface.ResolveAllMethodName))
                ? method.TypeArguments[0]
                : null;
    }

    // Whether method is the get named getName on the lookup's type named typeName.
    private static bool IsGet(IMethodSymbol method, string typeName, string getName)
    {
        return string.Equals(method.Name, getName, StringComparison.Ordinal)
            && LocatorSurface.IsLookupType(method.ContainingType, typeName);
    }
}
