// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// An assembly's <c>Register</c> method: the one place its services are made (the construction rule, Tim's
/// "keep-old-loosened"). It is recognised by shape, not by a list: a static method named <c>Register</c> whose one
/// parameter is the lookup's <c>Registrar</c>. Each per-OS assembly's is <c>PlatformServices.Register</c>
/// ("keep-platformservices"); every other assembly's is <c>Registration.Register</c>. A construction written in a lambda
/// or a local function inside it is inside it.
/// </summary>
internal static class RegisterMethod
{
    /// <summary>The name every assembly's registration method has. The single owner of this value.</summary>
    internal const string Name = "Register";

    /// <summary>The lookup's registrar type, the registration method's one parameter.</summary>
    internal const string RegistrarTypeName = "Registrar";

    /// <summary>The lookup's process-wide entry type.</summary>
    internal const string ServiceLookupTypeName = "ServiceLookup";

    /// <summary>
    /// Gets a value indicating whether <paramref name="method"/> is a registration method: static, named
    /// <c>Register</c>, taking exactly one <c>Denice.Composition.Registrar</c>.
    /// </summary>
    /// <param name="method">The method to test.</param>
    /// <returns><see langword="true"/> when the method is a registration method.</returns>
    internal static bool Is(IMethodSymbol? method)
    {
        return method is { IsStatic: true, MethodKind: MethodKind.Ordinary, Parameters.Length: 1 }
            && string.Equals(method.Name, Name, StringComparison.Ordinal)
            && WellKnownType.Is(method.Parameters[0].Type as INamedTypeSymbol, KnownNamespaces.DeniceComposition, RegistrarTypeName);
    }

    /// <summary>
    /// Gets the registration method that encloses <paramref name="containingSymbol"/>, looking out through lambdas and
    /// local functions, or <see langword="null"/> when none does.
    /// </summary>
    /// <param name="containingSymbol">The symbol that contains the code being analysed.</param>
    /// <returns>The enclosing registration method, or <see langword="null"/>.</returns>
    internal static IMethodSymbol? Enclosing(ISymbol? containingSymbol)
    {
        ISymbol? current = containingSymbol;
        while (current is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction or MethodKind.LocalFunction })
        {
            current = current.ContainingSymbol;
        }

        return current is IMethodSymbol method && Is(method) ? method : null;
    }

    /// <summary>
    /// Gets a value indicating whether code in <paramref name="containingSymbol"/> sits inside a registration method of
    /// <paramref name="assembly"/>.
    /// </summary>
    /// <param name="containingSymbol">The symbol that contains the code being analysed.</param>
    /// <param name="assembly">The assembly whose registration method it must be.</param>
    /// <returns><see langword="true"/> when it sits inside that assembly's registration method.</returns>
    internal static bool InsideOf(ISymbol? containingSymbol, IAssemblySymbol? assembly)
    {
        IMethodSymbol? register = Enclosing(containingSymbol);
        return register is not null && SymbolEqualityComparer.Default.Equals(register.ContainingAssembly, assembly);
    }
}
