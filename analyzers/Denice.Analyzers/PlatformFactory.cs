// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// The per-OS door identity — the static <c>Register</c> method on the <c>PlatformServices</c> type in the
/// <c>Denice.CrossPlatform</c> namespace, which registers the OS-divergent platform services with the lookup and
/// replaced <c>PlatformServices.Create()</c>. DN0029
/// checks that every call <c>Denice.Boundaries</c> or <c>Denice.Engine</c> makes into a per-OS assembly is this
/// method, so the "is this PlatformServices.Register" test lives here once. Each match anchors on full type identity
/// (namespace + name via <see cref="WellKnownType"/>) AND a static method named <c>Register</c>, a conjunction: a
/// method merely NAMED <c>Register</c>, or a <c>PlatformServices</c> type in another namespace, cannot self-grant the
/// match.
/// </summary>
internal static class PlatformFactory
{
    /// <summary>
    /// The simple name of the per-OS registration type — <c>PlatformServices</c>, declared in the
    /// <see cref="CrossPlatformBoundary.RootName"/> namespace in each per-OS assembly. Its static <c>Register</c> is the
    /// one door — the same shape as every assembly's <c>Registration.Register</c>.
    /// </summary>
    private const string TypeName = "PlatformServices";

    /// <summary>
    /// The name of the static door method — <c>Register</c>.
    /// </summary>
    private const string MethodName = "Register";

    /// <summary>
    /// Gets a value indicating whether <paramref name="method"/> is the per-OS door itself — the static
    /// <c>Register</c> method declared on the <c>PlatformServices</c> type in <c>Denice.CrossPlatform</c>.
    /// </summary>
    /// <param name="method">The method symbol to test.</param>
    /// <returns><see langword="true"/> when the method is the static <c>PlatformServices.Register</c> method.</returns>
    internal static bool Is(IMethodSymbol method)
    {
        return method.IsStatic
            && string.Equals(method.Name, MethodName, StringComparison.Ordinal)
            && IsFactoryType(method.ContainingType);
    }

    /// <summary>
    /// Gets a value indicating whether <paramref name="member"/>, used on <paramref name="type"/>, is a call to the
    /// per-OS door — the static <c>Register</c> on the <c>PlatformServices</c> type in
    /// <c>Denice.CrossPlatform</c>. This is the call-site shape DN0029 uses when it inspects a member use from
    /// <c>Denice.Boundaries</c> or <c>Denice.Engine</c> into a per-OS assembly, where the used member and the
    /// type it is used on arrive separately.
    /// </summary>
    /// <param name="member">The used member symbol.</param>
    /// <param name="type">The type the member is used on.</param>
    /// <returns><see langword="true"/> when the use is a call to the static <c>PlatformServices.Register</c> method.</returns>
    internal static bool Is(ISymbol member, INamedTypeSymbol type)
    {
        // Delegate to the IMethodSymbol shape so the identity conjunction lives in exactly one body (mirrors
        // OwnerClass.EnclosingType). For every operation kind DN0029 inspects, `type` is the member's containing
        // type; assert that and reuse Is(method).
        return member is IMethodSymbol method
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, type)
            && Is(method);
    }

    /// <summary>
    /// Gets a value indicating whether <paramref name="type"/> is the per-OS door TYPE itself — the
    /// <c>PlatformServices</c> type in the <c>Denice.CrossPlatform</c> namespace — regardless of which member of
    /// it is being reached. This is the door-TYPE identity DN0029's Engine gate tests when it inspects a written or
    /// carried reference to a per-OS type rather than a call, so the one <c>PlatformServices</c> identity is spelled
    /// here once and the type-reference half cannot drift from the call half. The assembly is deliberately NOT part of
    /// this conjunction: the type is declared in each of the three per-OS implementation assemblies under the same
    /// namespace, so the CALLER supplies the assembly half of the door's identity. DN0029 conjoins this check with
    /// <see cref="CrossPlatformBoundary.IsPerOsImplementationAssembly"/>, which is how a same-named decoy from a
    /// foreign assembly is rejected even where that rule's Engine-facing scope deliberately admits it.
    /// </summary>
    /// <param name="type">The type to test.</param>
    /// <returns><see langword="true"/> when the type is the per-OS <c>PlatformServices</c> registration type.</returns>
    internal static bool IsFactoryType(INamedTypeSymbol? type)
    {
        return WellKnownType.Is(type, CrossPlatformBoundary.RootName, TypeName);
    }
}
