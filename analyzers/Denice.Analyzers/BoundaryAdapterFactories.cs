// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// The one <c>Denice.Boundaries</c> identity <c>Denice.Engine</c> may call (DN0040): the static <c>Register</c>
/// method declared on <c>Registration</c>, in namespace AND assembly <c>Denice.Boundaries</c>. It replaced the
/// <c>ConsoleAdapter.Create</c> and <c>BuildInfoReader.Create</c> factories when each assembly began registering its
/// own services with the lookup. The identity is matched on assembly, namespace, type name, method name, and
/// staticness together through the shared <see cref="WellKnownType.IsInAssembly"/> conjunction, so a same-named type
/// in another namespace or another assembly cannot pose as a door. A method's RETURN TYPE grants nothing: a
/// Boundaries factory that hands back a service interface is rejected until this list is changed to name it, which is
/// an explicit rule change.
/// <para>
/// This follows the shape <see cref="PlatformFactory"/> established for the per-OS door — static plus method name plus
/// type identity — rather than sharing its body: the per-OS door and the Boundaries door are independent facts about
/// independent types that happen to share the <c>Register</c> spelling today.
/// </para>
/// </summary>
internal static class BoundaryAdapterFactories
{
    /// <summary>
    /// The one-line description of this door used in a diagnostic message, spelled here beside the list it describes
    /// so the message and the test can never name different sets.
    /// </summary>
    internal const string Description =
        "the Denice.Boundaries registration method (Registration.Register)";

    /// <summary>
    /// The name of the static door method — <c>Register</c>.
    /// </summary>
    private const string MethodName = "Register";

    /// <summary>
    /// The simple names of the permitted door types, each declared in namespace and assembly <c>Denice.Boundaries</c>.
    /// Exactly <c>Registration</c>; adding another is a rule change.
    /// </summary>
    private static readonly ImmutableArray<string> FactoryTypeNames = ImmutableArray.Create("Registration");

    /// <summary>
    /// Gets a value indicating whether <paramref name="member"/>, used on <paramref name="type"/>, is the permitted
    /// Boundaries door. This is the call-site shape DN0040 uses, where the used member and the
    /// type it is used on arrive separately from <see cref="MemberUseScanner"/>.
    /// </summary>
    /// <param name="member">The used member symbol.</param>
    /// <param name="type">The type the member is used on.</param>
    /// <returns><see langword="true"/> when the use is a call to the permitted door.</returns>
    internal static bool Is(ISymbol member, INamedTypeSymbol type)
    {
        return member is IMethodSymbol { IsStatic: true } method
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, type)
            && string.Equals(method.Name, MethodName, StringComparison.Ordinal)
            && IsFactoryType(type);
    }

    /// <summary>
    /// Gets a value indicating whether <paramref name="type"/> is a permitted door type, matched on namespace, name, and
    /// declaring assembly together.
    /// </summary>
    /// <param name="type">The type to test.</param>
    /// <returns><see langword="true"/> when the type is a permitted door type.</returns>
    private static bool IsFactoryType(INamedTypeSymbol type)
    {
        return FactoryTypeNames.Any(
            factoryTypeName =>
                WellKnownType.IsInAssembly(type, BoundaryAssembly.Name, factoryTypeName, BoundaryAssembly.Name));
    }
}
