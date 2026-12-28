// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// The service lookup's own members the rules key on, named once: <c>ServiceLookup.Start</c> and <c>ServiceLookup.Run</c>,
/// which start production (DN0017 pins both to <c>Program</c> in Denice.Runtime), and the two ways to get a service,
/// <c>ServiceLookup.Get&lt;T&gt;()</c> (a one-line forward to the locator's <c>IServiceLookup.Resolve&lt;T&gt;()</c>, which is
/// matched too, so a call through <c>ServiceLookup.Instance</c> is the same get) and a factory's <c>Resolver.Get&lt;T&gt;()</c>
/// (DN0042 bans a test getting the clock through any of them), with their <c>All&lt;T&gt;()</c> (and
/// <c>IServiceLookup.ResolveAll&lt;T&gt;()</c>), which DN0111 checks with them: what any of them asks for must be registered
/// on every OS the code runs on. Each lookup type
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
    /// Gets a value indicating whether <paramref name="text"/> may start production: it names <c>ServiceLookup.Start</c> or
    /// <c>ServiceLookup.Run</c>, the cheap text filter before the semantic check of <see cref="IsStart"/>.
    /// </summary>
    /// <param name="text">A source file's text.</param>
    /// <returns><see langword="true"/> when the text names either.</returns>
    internal static bool NamesStart(string text)
    {
        return text.IndexOf(ServiceLookupTypeName + "." + StartMethodName, StringComparison.Ordinal) >= 0
            || text.IndexOf(ServiceLookupTypeName + "." + RunMethodName, StringComparison.Ordinal) >= 0;
    }

    /// <summary>
    /// The service type <paramref name="member"/> gets from the lookup when it is <c>ServiceLookup.Get&lt;T&gt;()</c>,
    /// <c>IServiceLookup.Resolve&lt;T&gt;()</c> or <c>Resolver.Get&lt;T&gt;()</c>, called or captured: the <c>T</c> it was given.
    /// Otherwise <see langword="null"/>.
    /// </summary>
    /// <param name="member">The referenced member.</param>
    /// <returns>The requested service type, or <see langword="null"/> when the member is not a lookup <c>Get</c>.</returns>
    internal static ITypeSymbol? RequestedType(ISymbol member) => LookedUp(member, all: false, resolver: true);

    /// <summary>
    /// The type <paramref name="member"/> asks the lookup for when it is a <c>Get&lt;T&gt;()</c> or an
    /// <c>All&lt;T&gt;()</c> of <c>ServiceLookup</c> or of a factory's <c>Resolver</c>, or the locator's
    /// <c>IServiceLookup.Resolve&lt;T&gt;()</c> or <c>IServiceLookup.ResolveAll&lt;T&gt;()</c>, called or captured: the
    /// <c>T</c> it was given, which a registration must locate. Otherwise <see langword="null"/>.
    /// </summary>
    /// <param name="member">The referenced member.</param>
    /// <returns>The type asked for, or <see langword="null"/> when the member is not a lookup <c>Get</c> or <c>All</c>.</returns>
    internal static ITypeSymbol? LookedUpType(ISymbol member) => LookedUp(member, all: false, resolver: true) ?? LookedUp(member, all: true, resolver: true);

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
        return LookedUp(member, isAll, resolver: false);
    }

    // The T of a one-type-argument get, or with all a get of every item: of ServiceLookup, of the locator's IServiceLookup
    // and, with resolver, of a factory's Resolver; otherwise null.
    private static ITypeSymbol? LookedUp(ISymbol member, bool all, bool resolver)
    {
        string get = all ? AllMethodName : GetMethodName;
        string resolve = all ? LocatorSurface.ResolveAllMethodName : LocatorSurface.ResolveMethodName;
        return member is IMethodSymbol { MethodKind: MethodKind.Ordinary, TypeArguments.Length: 1 } method
            && (IsGet(method, ServiceLookupTypeName, get)
                || IsGet(method, LocatorSurface.LookupInterfaceName, resolve)
                || (resolver && IsGet(method, ResolverTypeName, get)))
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
