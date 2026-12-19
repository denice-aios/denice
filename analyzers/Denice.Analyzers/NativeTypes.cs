// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// The one reading of what a native type is, for <see cref="NoPublicNativeTypesAnalyzer"/> (DN0108) and
/// <see cref="NativeCodeOnlyInNativeAssemblyAnalyzer"/> (DN0116); the COM interface reading is shared with the Resource and
/// borrow rules (<see cref="NativeThings"/>).
/// </summary>
internal static class NativeTypes
{
    /// <summary>Gets a value indicating whether a type is native or reaches a native type through a generic
    /// argument, an array element or a pointer target.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it is or does.</returns>
    internal static bool Contains(ITypeSymbol type) => Contains(type, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));

    /// <summary>Gets a value indicating whether a declared named type is itself native: a native struct, a native
    /// callback delegate or a COM interface.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    internal static bool IsNativeDeclaration(INamedTypeSymbol type) =>
        IsNativeDeclaration(type, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));

    /// <summary>Gets a value indicating whether an interface is a COM interface: declared with <c>[ComImport]</c> or
    /// <c>[GeneratedComInterface]</c>.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    internal static bool IsComInterface(INamedTypeSymbol type)
    {
        INamedTypeSymbol definition = type.OriginalDefinition;
        return definition.TypeKind == TypeKind.Interface
            && (Has(definition, KnownNamespaces.SystemRuntimeInteropServices, "ComImportAttribute")
                || Has(definition, KnownNamespaces.SystemRuntimeInteropServicesMarshalling, "GeneratedComInterfaceAttribute"));
    }

    /// <summary>Gets a value indicating whether a type is declared with <c>[StructLayout(LayoutKind.Sequential)]</c> or
    /// <c>[StructLayout(LayoutKind.Explicit)]</c>, a byte-for-byte native struct; <c>LayoutKind.Auto</c> is managed.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    internal static bool HasNativeLayout(INamedTypeSymbol type) =>
        type.GetAttributes().Any(attribute => WellKnownType.Is(attribute.AttributeClass, KnownNamespaces.SystemRuntimeInteropServices, "StructLayoutAttribute")
            && attribute.ConstructorArguments.Length == 1
            && attribute.ConstructorArguments[0].Value is { } kind
            && Convert.ToInt32(kind, CultureInfo.InvariantCulture) != (int)LayoutKind.Auto);

    private static bool Contains(ITypeSymbol type, HashSet<ITypeSymbol> visited)
    {
        if (!visited.Add(type))
        {
            return false;
        }

        return type switch
        {
            IPointerTypeSymbol or IFunctionPointerTypeSymbol => true,
            IArrayTypeSymbol array => Contains(array.ElementType, visited),
            INamedTypeSymbol named => named.SpecialType is SpecialType.System_IntPtr or SpecialType.System_UIntPtr
                || IsNativeDeclaration(named, visited)
                || named.TypeArguments.Any(argument => Contains(argument, visited)),
            _ => false,
        };
    }

    private static bool IsNativeDeclaration(INamedTypeSymbol type, HashSet<ITypeSymbol> visited)
    {
        INamedTypeSymbol definition = type.OriginalDefinition;
        return definition.TypeKind switch
        {
            TypeKind.Struct => HasNativeLayout(definition) || definition.GetMembers().OfType<IFieldSymbol>()
                .Any(field => !field.IsStatic && Contains(field.Type, visited)),
            TypeKind.Delegate => Has(definition, KnownNamespaces.SystemRuntimeInteropServices, "UnmanagedFunctionPointerAttribute")
                || (definition.DelegateInvokeMethod is { } invoke
                    && (Contains(invoke.ReturnType, visited) || invoke.Parameters.Any(parameter => Contains(parameter.Type, visited)))),
            TypeKind.Interface => IsComInterface(definition),
            _ => false,
        };
    }

    private static bool Has(INamedTypeSymbol type, string containingNamespace, string name) =>
        type.GetAttributes().Any(attribute => WellKnownType.Is(attribute.AttributeClass, containingNamespace, name));
}
