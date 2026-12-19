// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// The service lookup's own members the rules key on, named once: <c>ServiceLookup.Start</c>, which starts production
/// (DN0017 pins it to <c>Program</c> in Denice.Runtime), and the two ways to get a service, <c>ServiceLookup.Get&lt;T&gt;()</c>
/// and a factory's <c>Resolver.Get&lt;T&gt;()</c> (DN0042 bans a test getting the clock through either). Each lookup type
/// is matched by namespace, name AND the lookup's own assembly through <see cref="WellKnownType.IsInAssembly"/>, so a type
/// merely named <c>ServiceLookup</c> or <c>Resolver</c> elsewhere is never the lookup.
/// </summary>
internal static class LookupMembers
{
    /// <summary>
    /// The start method as a diagnostic message spells it, <c>ServiceLookup.Start</c>, held next to
    /// <see cref="IsStart"/>, the predicate that decides it.
    /// </summary>
    internal const string StartDescription = ServiceLookupTypeName + "." + StartMethodName;

    // The lookup's process-wide entry type, Denice.Composition.ServiceLookup.
    private const string ServiceLookupTypeName = "ServiceLookup";

    // The resolver a registration factory is handed, Denice.Composition.Resolver.
    private const string ResolverTypeName = "Resolver";

    private const string StartMethodName = "Start";

    private const string GetMethodName = "Get";

    // ServiceLookup's lookup of a service already got, for paths that must never allocate.
    private const string RememberedMethodName = "Remembered";

    /// <summary>
    /// Gets a value indicating whether <paramref name="member"/> is <c>ServiceLookup.Start</c>, called or captured.
    /// </summary>
    /// <param name="member">The referenced member.</param>
    /// <returns><see langword="true"/> when the member is the lookup's <c>Start</c>.</returns>
    internal static bool IsStart(ISymbol member)
    {
        return member is IMethodSymbol { IsStatic: true, MethodKind: MethodKind.Ordinary } method
            && string.Equals(method.Name, StartMethodName, StringComparison.Ordinal)
            && IsLookupType(method.ContainingType, ServiceLookupTypeName);
    }

    /// <summary>
    /// The service type <paramref name="member"/> gets from the lookup when it is <c>ServiceLookup.Get&lt;T&gt;()</c> or
    /// <c>Resolver.Get&lt;T&gt;()</c>, called or captured: the <c>T</c> it was given. Otherwise <see langword="null"/>.
    /// </summary>
    /// <param name="member">The referenced member.</param>
    /// <returns>The requested service type, or <see langword="null"/> when the member is not a lookup <c>Get</c>.</returns>
    internal static ITypeSymbol? RequestedType(ISymbol member)
    {
        return member is IMethodSymbol { MethodKind: MethodKind.Ordinary, TypeArguments.Length: 1 } method
            && (string.Equals(method.Name, GetMethodName, StringComparison.Ordinal) || string.Equals(method.Name, RememberedMethodName, StringComparison.Ordinal))
            && (IsLookupType(method.ContainingType, ServiceLookupTypeName)
                || IsLookupType(method.ContainingType, ResolverTypeName))
                ? method.TypeArguments[0]
                : null;
    }

    private static bool IsLookupType(INamedTypeSymbol? type, string typeName) =>
        WellKnownType.IsInAssembly(type, KnownNamespaces.DeniceComposition, typeName, ServiceType.LookupAssemblyName);
}
