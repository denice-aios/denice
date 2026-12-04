// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// What a service is, by structure and with no list (Tim, 2026-12-04: every interface-backed thing is a service:
/// registered in the lookup, fetched with Get at the point of use, never stored in a field or a static). A service type is
/// one of these.
/// <list type="bullet">
/// <item>an interface declared in a Denice assembly (any assembly whose name starts with <c>Denice</c>), other than a COM
/// interface: a COM interface's shape is the operating system's, its objects are handed across by the OS, and the lookup
/// never hands one out;</item>
/// <item>a class or struct declared in a Denice assembly that implements such an interface;</item>
/// <item>the clock, <c>System.TimeProvider</c>, and anything derived from it.</item>
/// </list>
/// The lookup's own assembly is never a service (it holds the services). The rules that ask "is this a service" (DN0024,
/// DN0044, DN0045) all ask here, so the answer is spelled once.
/// </summary>
internal static class ServiceType
{
    /// <summary>The prefix every Denice assembly name starts with. The single owner of this value for the service rules.</summary>
    internal const string DeniceAssemblyPrefix = "Denice";

    /// <summary>The assembly of the one central lookup, which holds the services and is exempt from every service rule.</summary>
    internal const string LookupAssemblyName = "Denice.Composition";

    /// <summary>The namespace of the lookup's types.</summary>
    internal const string LookupNamespace = "Denice.Composition";

    /// <summary>
    /// Gets a value indicating whether <paramref name="type"/> itself is a service type (not looking inside it).
    /// </summary>
    /// <param name="type">The type to test.</param>
    /// <returns><see langword="true"/> when the type is a service type.</returns>
    internal static bool Is(INamedTypeSymbol type)
    {
        return IsServiceInterface(type) || IsServiceClass(type) || IsClock(type);
    }

    /// <summary>
    /// Gets a value indicating whether a service type appears anywhere in <paramref name="type"/>'s tree: the type itself,
    /// a generic argument, an array element or a pointer target (<c>Func&lt;IFoo&gt;</c>, <c>List&lt;Foo&gt;</c>).
    /// </summary>
    /// <param name="type">The type to test.</param>
    /// <returns><see langword="true"/> when the tree holds a service type.</returns>
    internal static bool InTree(ITypeSymbol? type) => TypeTree.Any(type, Is);

    /// <summary>
    /// Gets a value indicating whether <paramref name="type"/> is a class or struct declared in a Denice assembly that
    /// implements a service interface: the class whose objects are made only in its assembly's <c>Register</c> method.
    /// </summary>
    /// <param name="type">The type to test.</param>
    /// <returns><see langword="true"/> when the type is a service class.</returns>
    internal static bool IsServiceClass(INamedTypeSymbol type)
    {
        return type.TypeKind is TypeKind.Class or TypeKind.Struct
            && IsDenice(type.ContainingAssembly)
            && type.AllInterfaces.Any(IsServiceInterface);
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
            && !string.Equals(name, LookupAssemblyName, StringComparison.Ordinal);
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
    /// Gets a value indicating whether a service type is held anywhere inside <paramref name="type"/>: in its own tree, or,
    /// for a Denice class or struct in that tree, in the tree of any of its instance fields, all the way down (Tim's "close":
    /// the rule looks through the fields of what a static holds). Cycles are walked once.
    /// </summary>
    /// <param name="type">The type to look inside.</param>
    /// <returns><see langword="true"/> when a service type is held somewhere inside.</returns>
    internal static bool HeldInside(ITypeSymbol? type)
    {
        return HeldInside(type, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));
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

    private static bool HeldInside(ITypeSymbol? type, HashSet<ITypeSymbol> visited)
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

    private static bool IsServiceInterface(INamedTypeSymbol type)
    {
        return type.TypeKind == TypeKind.Interface
            && IsDenice(type.ContainingAssembly)
            && !IsComInterface(type);
    }

    private static bool IsClock(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (WellKnownType.Is(current, KnownNamespaces.System, "TimeProvider"))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsComInterface(INamedTypeSymbol type)
    {
        return type.GetAttributes().Any(attribute =>
            WellKnownType.Is(attribute.AttributeClass, KnownNamespaces.SystemRuntimeInteropServicesMarshalling, "GeneratedComInterfaceAttribute")
            || WellKnownType.Is(attribute.AttributeClass, KnownNamespaces.SystemRuntimeInteropServices, "ComImportAttribute"));
    }
}
